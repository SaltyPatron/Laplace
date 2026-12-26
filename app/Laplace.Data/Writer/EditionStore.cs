using System.Diagnostics;
using Laplace.Engine.Core;
using Npgsql;

namespace Laplace.Data.Writer;

public sealed class EditionStore(WriterRuntime runtime)
{
    private static readonly SemaphoreSlim gate = new(1, 1);
    private string Lineage => runtime.Scope ?? throw new InvalidOperationException("A writer identity is required.");
    private string Prefix(Guid project) => $"{Lineage}/{project:N}/";
    public bool Available => runtime.Scope is not null && File.Exists(runtime.Engine)
        && Directory.Exists(runtime.Recipes) && !string.IsNullOrWhiteSpace(runtime.ConnInfo);

    // The registry's "name" is a display label. It may be abbreviated to a
    // handle. Resolve the stored record, check its lineage, then parse its scope.
    private async Task<List<(Guid Project, EditionReceipt Receipt)>> RegistrationsAsync(NpgsqlConnection db, CancellationToken ct)
    {
        var prefix = Lineage + "/";
        await using var cmd = new NpgsqlCommand("""
            SELECT witness::text, laplace_text(record_id), lineage::text, trust
            FROM laplace_witnesses_named() WHERE lineage=@lineage::blake3 ORDER BY witness
            """, db);
        cmd.Parameters.AddWithValue("lineage", Hash128.Text(Lineage).ToHex());
        var entries = new List<(Guid, EditionReceipt)>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            if (r.IsDBNull(1) || !r.GetString(1).StartsWith(prefix, StringComparison.Ordinal)) continue;
            var fields = r.GetString(1)[prefix.Length..].Split('/');
            if (fields is [var project, { Length: 32 } root] && root.All(Uri.IsHexDigit)
                && Guid.TryParseExact(project, "N", out var id))
                entries.Add((id, new(r.GetString(0), root, r.GetString(2), r.GetDouble(3))));
        }
        return entries;
    }

    private async Task<EditionReceipt[]> FindAsync(NpgsqlConnection db, Guid project, CancellationToken ct) =>
        (await RegistrationsAsync(db, ct)).Where(x => x.Project == project).Select(x => x.Receipt).ToArray();

    public async Task<List<LibraryEntry>> LibraryAsync(CancellationToken ct)
    {
        await using var db = await runtime.Open(ct);
        var entries = await RegistrationsAsync(db, ct);
        if (entries.Count == 0) return [];
        await using var cmd = new NpgsqlCommand("""
            SELECT e.entity::text,laplace_text((laplace_parts(h.path))[1])
            FROM physicality e JOIN physicality h ON h.entity=(laplace_parts(e.path))[1]
            WHERE e.entity=ANY(@ids::blake3[])
            """, db);
        cmd.Parameters.AddWithValue("ids", entries.Select(x => x.Receipt.Root).Distinct().ToArray());
        var titles = new Dictionary<string, string>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            if (!r.IsDBNull(1)) titles[r.GetString(0)] = r.GetString(1);
        return entries.Select(x => new LibraryEntry(x.Project, x.Receipt.Witness, x.Receipt.Root,
            titles.GetValueOrDefault(x.Receipt.Root) ?? "Unreadable edition")).OrderBy(x => x.Title, StringComparer.Ordinal).ToList();
    }

    public async Task<object?> RestoreAsync(Guid project, string witness, CancellationToken ct)
    {
        await using var db = await runtime.Open(ct);
        var own = (await FindAsync(db, project, ct)).SingleOrDefault(e => e.Witness == witness)
            ?? throw new ArgumentException("Unknown project witness.");
        return await new EditionReader(db).SourceAsync(own, ct);
    }

    public sealed record RecordedReading(string Cut, string Scene, int Beat, string Account,
        string Person, string Reader, int Slot, string Mark, string? Term, string? Example,
        string? Lesson, bool Disputed, string? Resolved);

    public sealed record Perception(string Cut, string Scene, int Beat, string Occurrence,
        string Person, string Reader, long? Age, string? Medium, string Reception,
        string? Words, string? Mode, string? Relation, string? LifeStage);

    private static string? Optional(NpgsqlDataReader row, int index) =>
        row.IsDBNull(index) ? null : row.GetString(index);

    public Task<List<Perception>> PerceptionsAsync(Guid project, string witness, CancellationToken ct) =>
        QueryEditionAsync(project, witness, """
            SELECT laplace_text(cut_name),laplace_text(scene_name),beat,occurrence::text,
                   person::text,laplace_text(reader),age,medium,reception,laplace_text(words),
                   laplace_text(speech_act),relation::text,life_stage::text
            FROM laplace_perceptions(@root::blake3,@witness::blake3)
            """, r => new Perception(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3),
                r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetInt64(6), Optional(r, 7),
                r.GetString(8), Optional(r, 9), Optional(r, 10), Optional(r, 11), Optional(r, 12)), ct);

    public Task<List<RecordedReading>> ReadingsAsync(Guid project, string witness, CancellationToken ct) =>
        QueryEditionAsync(project, witness, """
            SELECT laplace_text(cut_name),laplace_text(scene_name),beat,account::text,
                   person::text,laplace_text(reader),slot,laplace_text(mark),laplace_text(term),
                   example::text,lesson::text,disputed,resolved::text
            FROM laplace_aligned_readings(@root::blake3,@witness::blake3)
            """, r => new RecordedReading(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3),
                r.GetString(4), r.GetString(5), r.GetInt32(6), r.GetString(7), Optional(r, 8), Optional(r, 9),
                Optional(r, 10), r.GetBoolean(11), Optional(r, 12)), ct);

    private async Task<List<T>> QueryEditionAsync<T>(Guid project, string witness, string sql,
        Func<NpgsqlDataReader,T> map, CancellationToken ct)
    {
        if (!Available) throw new InvalidOperationException("No local Laplace installation selected.");
        await using var db = await runtime.Open(ct);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var own = (await FindAsync(db, project, ct)).SingleOrDefault(e => e.Witness == witness)
            ?? throw new ArgumentException("Unknown project witness.");
        await using var cmd = new NpgsqlCommand(sql, db);
        cmd.Parameters.AddWithValue("root", own.Root);
        cmd.Parameters.AddWithValue("witness", own.Witness);
        var result = new List<T>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add(map(reader));
        return result;
    }

    public async Task<StoredConversation[]> ConversationsAsync(Guid project, string witness, CancellationToken ct)
    {
        if (!Available) throw new InvalidOperationException("No local Laplace installation selected.");
        await using var db = await runtime.Open(ct);
        var own = (await FindAsync(db, project, ct)).SingleOrDefault(e => e.Witness == witness)
            ?? throw new ArgumentException("Unknown project witness.");
        return await new EditionReader(db).ReadAsync(own, ct);
    }

    internal static async Task<SourceRecord[]> ReadAsync(NpgsqlConnection db, string[] ids, string witness, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT claim::text, context::text, occurrences, score
            FROM laplace_testimony(@ids::blake3[],ARRAY[@w::blake3]) WHERE source=@w::blake3
            """, db);
        cmd.Parameters.AddWithValue("ids", ids);
        cmd.Parameters.AddWithValue("w", witness);
        var records = new List<SourceRecord>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) records.Add(new(r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetDouble(3)));
        return records.ToArray();
    }

    private async Task<string?> NativeAsync(string operation, params string[] args)
    {
        var start = new ProcessStartInfo(runtime.Engine!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var part in new[] { operation, "-d", runtime.ConnInfo!, "-j", "2" }.Concat(args))
            start.ArgumentList.Add(part);
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Laplace could not start.");
        var output = child.StandardOutput.ReadToEndAsync();
        var error = child.StandardError.ReadToEndAsync();
        try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(3)); }
        catch (TimeoutException)
        {
            if (!child.HasExited) child.Kill(true);
            await child.WaitForExitAsync();
            await Task.WhenAll(output, error);
            return $"Laplace {operation} timed out.";
        }
        await Task.WhenAll(output, error);
        return child.ExitCode == 0 ? null : $"Laplace {operation} exited with code {child.ExitCode}.";
    }

    private async Task<string?> AdmitAsync(EditionGraph graph, Guid project)
    {
        var temp = Directory.CreateTempSubdirectory("ScriptWriter-");
        try
        {
            var recipes = temp.CreateSubdirectory("recipes");
            var formats = recipes.CreateSubdirectory("formats");
            File.Copy(Path.Combine(runtime.Recipes!, "formats", "xml.format"), Path.Combine(formats.FullName, "xml.format"));
            File.Copy(Path.Combine(runtime.Recipes!, "file.recipe"), Path.Combine(recipes.FullName, "file.recipe"));
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Recipes", "manuscript.recipe"), Path.Combine(recipes.FullName, "manuscript.recipe"));
            var file = Path.Combine(temp.FullName, "edition.floor");
            graph.WriteXml(file);
            var name = Prefix(project) + graph.Root;
            if (System.Text.Encoding.UTF8.GetByteCount(name) >= 128) throw new ArgumentException("Witness name is too long.");
            return await NativeAsync("witness", "-r", recipes.FullName, "--class", "UserPromptContent", "--as",
                name, "--lineage", Lineage, file);
        }
        finally { temp.Delete(true); }
    }

    public async Task<GraphReceipt> ExecuteAsync(EditionInput input, string action, string? remove, CancellationToken ct)
    {
        if (!Available) throw new InvalidOperationException("The native writer is unavailable on this host.");
        var graph = new EditionGraph(input);
        await using var db = await runtime.Open(ct);
        await graph.ComposeAsync(db, ct);
        if (action != "inspect" && input.Expected != graph.Root)
            throw new InvalidOperationException("The draft changed. Inspect its current version before recording or forgetting.");
        await gate.WaitAsync(ct);
        try
        {
            string? warning = null;
            var editions = await FindAsync(db, input.Project, ct);
            if (action == "record" && !editions.Any(x => x.Root == graph.Root))
            {
                // A CLI failure can follow publication. Always reconcile against
                // the registered scope and actual paths before reporting the result.
                warning = await AdmitAsync(graph, input.Project);
                editions = await FindAsync(db, input.Project, CancellationToken.None);
            }
            if (action == "forget")
            {
                var target = editions.SingleOrDefault(x => x.Witness == remove) ??
                    throw new ArgumentException("Select a witness belonging to this project in this workspace.");
                warning = await NativeAsync("forget", "--trunk", target.Witness);
                editions = await FindAsync(db, input.Project, CancellationToken.None);
                if (editions.Any(x => x.Witness == target.Witness) ||
                    (await ReadAsync(db, [target.Root], target.Witness, CancellationToken.None)).Length != 0)
                    throw new InvalidOperationException((warning + " The edition still has testimony from that witness.").Trim());
            }
            var current = editions.SingleOrDefault(x => x.Root == graph.Root);
            if (current is null)
            {
                if (action == "record") throw new InvalidOperationException((warning + " No registered manuscript witness was found after recording.").Trim());
                return new(graph.Ids, editions, [], false, warning);
            }
            var records = await ReadAsync(db, graph.Claims, current.Witness, ct);
            var verified = graph.Claims.All(id => records.Any(r => r.Claim == id && r.Occurrences > 0 && r.Score == 1))
                && await graph.VerifyPathsAsync(db, ct);
            return new(graph.Ids, editions, records, verified, warning);
        }
        finally { gate.Release(); }
    }

    // Exact, witnessed ISO names only. The writer retains every original spelling.
    public async Task<Dictionary<string, string[]>> LanguagesAsync(string[] names, CancellationToken ct)
    {
        await using var db = await runtime.Open(ct);
        var nameIds = names.Select(n => Hash128.Text(n).ToHex()).ToArray();
        await using var cmd = new NpgsqlCommand("""
            SELECT i,laplace_text((laplace_parts(path))[1]) FROM laplace_claims_each(
                @nameIds::blake3[],NULL,'{}','{}',2::smallint,
                ARRAY[@nameRel::blake3],3,NULL,
                ARRAY(SELECT witness FROM laplace_witnesses_named() WHERE record_id=@isoId::blake3))
            """, db);
        cmd.Parameters.AddWithValue("nameIds", nameIds);
        cmd.Parameters.AddWithValue("nameRel", Hash128.Text("name").ToHex());
        cmd.Parameters.AddWithValue("isoId", Hash128.Text("ISO 639").ToHex());
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var rows = names.Distinct().ToDictionary(n => n, _ => new SortedSet<string>(StringComparer.Ordinal));
        while (await reader.ReadAsync(ct)) rows[names[(int)reader.GetInt64(0) - 1]].Add(reader.GetString(1));
        return rows.ToDictionary(x => x.Key, x => x.Value.ToArray());
    }
}
