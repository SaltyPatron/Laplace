using Npgsql;

namespace Laplace.Data.Writer;

public sealed record StoredLine(string Id, string? Speaker, string? Language, string Text,
    string? Account, string? Source, string? Context);
public sealed record StoredConversation(string Cut, string Id, StoredLine[] Lines);

// Walk the authored exchange format from a registered source. No draft, expected
// answers or client-supplied constituent handles are needed for this read.
internal sealed partial class EditionReader(NpgsqlConnection db)
{
    private readonly Dictionary<string, string[]> paths = [];
    private readonly Dictionary<string, string> labels = [];
    private string[] Parts(string id) => paths.TryGetValue(id, out var p) ? p : throw new InvalidDataException();
    private string Text(string id) => labels.TryGetValue(id, out var value) ? value : throw new InvalidDataException();

    private async Task LoadAsync(IEnumerable<string> ids, bool text, CancellationToken ct)
    {
        string[] missing = ids.Distinct().Where(i => text ? !labels.ContainsKey(i) : !paths.ContainsKey(i)).ToArray();
        if (missing.Length == 0) return;
        if (missing.Length > 50000) throw new InvalidDataException();
        await using var cmd = new NpgsqlCommand(text
            ? "SELECT entity::text,content FROM laplace_text_batch(@ids::blake3[])"
            : "SELECT entity::text,laplace_parts(path)::text[] FROM physicality WHERE entity=ANY(@ids::blake3[])", db);
        cmd.Parameters.AddWithValue("ids", missing);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            if (r.IsDBNull(1)) continue;
            if (text) labels[r.GetString(0)] = r.GetString(1);
            else paths[r.GetString(0)] = r.GetFieldValue<string[]>(1);
        }
    }

    public async Task<StoredConversation[]> ReadAsync(EditionReceipt edition, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var receipt = await EditionStore.ReadAsync(db, [edition.Root], edition.Witness, ct);
        if (!receipt.Any(r => r.Claim == edition.Root && r.Score == 1)) throw new InvalidDataException();
        await LoadAsync([edition.Root], false, ct);
        var set = Parts(edition.Root)[2];
        await LoadAsync([set], false, ct);
        var cuts = Parts(set).Skip(1).ToArray();
        await LoadAsync(cuts, false, ct);
        await LoadAsync(cuts.Select(c => Parts(c)[1]), true, ct);
        await LoadAsync(cuts.Select(c => Parts(c)[3]), false, ct);
        string[] keys = ["conversation", "conversations", "Says", "Denies", "Shows", "Retells", "pending claim", "performer", "language", "story language", "text", "cites", "Dialogue"];
        await using (var cmd = new NpgsqlCommand("SELECT v,laplace_text_id(v)::text FROM unnest(@keys) v", db))
        {
            cmd.Parameters.AddWithValue("keys", keys);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) labels[reader.GetString(1)] = reader.GetString(0);
        }
        var threads = cuts.Where(c => labels.GetValueOrDefault(Parts(c)[3]) != "conversations").SelectMany(c => Parts(Parts(c)[3]).Skip(1)
            .Select(conversation => (cut: Text(Parts(c)[1]), conversation))).ToArray();
        await LoadAsync(threads.Select(t => t.conversation), false, ct);
        if (threads.Any(t => Text(Parts(t.conversation)[0]) != "conversation")) throw new InvalidDataException();
        var lines = threads.SelectMany(t => Parts(t.conversation).Skip(1)).Distinct().ToArray();
        if (lines.Length == 0) return [];
        await LoadAsync(lines, false, ct);
        var accounts = lines.Where(l => Parts(l).Length == 3 && labels.GetValueOrDefault(Parts(l)[1]) is "Says" or "Denies" or "Shows" or "Retells").ToArray();
        var records = accounts.Length == 0 ? [] : await EditionStore.ReadAsync(db, accounts, edition.Witness, ct);
        var context = records.Where(r => r.Score == 1).GroupBy(r => r.Claim).ToDictionary(g => g.Key, g => g.First().Context);
        if (accounts.Any(a => !context.ContainsKey(a))) throw new InvalidDataException();
        string Event(string line) => context.ContainsKey(line) || labels.GetValueOrDefault(Parts(line)[1]) == "pending claim" ? Parts(line)[0] : line;
        await LoadAsync(lines.Select(Event), false, ct);
        await LoadAsync(lines.SelectMany(l => Parts(Event(l)).Skip(1)), false, ct);
        string[]? Field(string l, params string[] names) => Parts(Event(l)).Skip(1).Select(id => paths.GetValueOrDefault(id))
            .FirstOrDefault(p => p is { Length: >= 2 } && names.Contains(labels.GetValueOrDefault(p[0])));
        await LoadAsync(lines.Select(l => Field(l, "performer")?.Last()).OfType<string>(), false, ct);
        string? Speaker(string line) => Field(line, "performer") is { } p ? Parts(p[^1])[1] : null;
        await LoadAsync(lines.SelectMany(l => new[] { Speaker(l), Field(l, "text")?[1], Field(l, "language", "story language")?[1] }).OfType<string>(), true, ct);
        string? Render(string? id) => id is null ? null : Text(id);
        StoredLine Line(string l)
        {
            if (Text(Parts(Event(l))[0]) != "Dialogue") throw new InvalidDataException();
            return new(l, Render(Speaker(l)), Render(Field(l, "language", "story language")?[1]),
                Render(Field(l, "text")?[1]) ?? "", context.ContainsKey(l) ? Text(Parts(l)[1]) : null,
                Field(l, "cites")?[1], context.GetValueOrDefault(l));
        }
        return threads.Select(t => new StoredConversation(t.cut, t.conversation,
            Parts(t.conversation).Skip(1).Select(Line).ToArray())).ToArray();
    }
}
