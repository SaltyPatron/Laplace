using System.Text.Json;
using System.Xml;
using Npgsql;

namespace Laplace.Data.Writer;

public sealed record EditionInput(Guid Project, JsonElement[] Nodes, int[] Accounts, string? Expected, int[]? Languages);
public sealed record EditionReceipt(string Witness, string Root, string Lineage, double Trust);
public sealed record SourceRecord(string Claim, string Context, long Occurrences, double Score);
public sealed record GraphReceipt(string[] Ids, EditionReceipt[] Editions, SourceRecord[] Records, bool Verified, string? Warning = null);

// Indices are file-local XML references. Only the native recipe and the PG
// operators make content identities. The last node is the edition assertion.
internal sealed class EditionGraph
{
    private sealed record Part(string? Text, int[] Children, int Depth);
    private readonly List<Part> parts = [];
    private readonly HashSet<int> accounts;
    private readonly HashSet<int> languages;
    public string[] Ids { get; }
    public string Root => Ids[^1];
    public string[] Claims => accounts.Concat(languages).Select(i => Ids[i]).Append(Root).Distinct().ToArray();
    private static void Require(bool valid)
    {
        if (!valid) throw new ArgumentException("Invalid manuscript structure or size.");
    }
    public EditionGraph(EditionInput input)
    {
        Require(input.Project != Guid.Empty && input.Nodes is { Length: >= 3 and <= 50000 }
            && input.Accounts is { Length: <= 10000 });
        int characters = 0, edges = 0;
        foreach (var element in input.Nodes)
        {
            if (element.ValueKind == JsonValueKind.String)
            {
                var text = element.GetString()!;
                characters += text.Length;
                Require(text.Length > 0 && !text.Contains('\0') && characters <= 2000000);
                XmlConvert.VerifyXmlChars(text);
                parts.Add(new(text, [], 0));
                continue;
            }
            Require(element.ValueKind == JsonValueKind.Array && element.GetArrayLength() is >= 2 and <= 20000);
            var children = element.EnumerateArray().Select(v =>
                v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : -1).ToArray();
            edges += children.Length;
            Require(edges <= 200000 && children.All(i => i >= 0 && i < parts.Count));
            int level = 1 + children.Max(i => parts[i].Depth);
            Require(level <= 96);
            parts.Add(new(null, children, level));
        }
        var reachable = new HashSet<int> { parts.Count - 1 };
        for (int i = parts.Count - 1; i >= 0; i--)
        {
            Require(reachable.Contains(i));
            reachable.UnionWith(parts[i].Children);
        }
        var root = parts[^1].Children;
        Require(root.Length == 3 && parts[root[1]].Text == "contains" && parts[root[0]].Depth > 0 && parts[root[2]].Depth > 0);
        accounts = input.Accounts.ToHashSet();
        foreach (var index in accounts)
        {
            Require(index >= 0 && index < parts.Count - 1);
            var a = parts[index].Children;
            Require(a.Length == 3 && parts[a[0]].Depth > 0 && parts[a[2]].Children.Length == 3 &&
                parts[a[1]].Text is "Says" or "Denies" or "Shows" or "Retells");
        }
        languages = (input.Languages ?? []).ToHashSet();
        Require(languages.Count <= 256);
        foreach (var index in languages)
        {
            Require(index >= 0 && index < parts.Count - 1);
            var a = parts[index].Children;
            Require(a.Length == 3 && parts[a[0]].Text is { Length: <= 128 } && parts[a[1]].Text == "name"
                && parts[a[2]].Text is { Length: <= 512 });
        }
        Ids = new string[parts.Count];
    }

    public async Task ComposeAsync(NpgsqlConnection db, CancellationToken ct)
    {
        foreach (var level in Enumerable.Range(0, parts.Count).GroupBy(i => parts[i].Depth).OrderBy(g => g.Key))
        {
            var values = level.Select(i => parts[i].Text ?? string.Join(',', parts[i].Children.Select(j => Ids[j]))).ToArray();
            string sql = level.Key == 0
                ? "SELECT laplace_text_id(v)::text FROM unnest(@items) WITH ORDINALITY s(v,n) ORDER BY n"
                : "SELECT laplace_compose(string_to_array(v,',')::blake3[])::text FROM unnest(@items) WITH ORDINALITY s(v,n) ORDER BY n";
            await using var cmd = new NpgsqlCommand(sql, db);
            cmd.Parameters.AddWithValue("items", values);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            foreach (var i in level)
            {
                Require(await reader.ReadAsync(ct) && !reader.IsDBNull(0));
                Ids[i] = reader.GetString(0);
            }
        }
    }

    public void WriteXml(string path)
    {
        using var writer = XmlWriter.Create(path, new XmlWriterSettings
        {
            Encoding = new System.Text.UTF8Encoding(false),
            NewLineHandling = NewLineHandling.Entitize,
            OmitXmlDeclaration = true
        });
        writer.WriteStartElement("Manuscript");
        void Write(string element, int i)
        {
            writer.WriteStartElement(element);
            if (element == "Node") writer.WriteAttributeString("id", XmlConvert.ToString(i));
            foreach (var j in parts[i].Children)
            {
                if (parts[j].Text is string text)
                {
                    writer.WriteStartElement("Leaf");
                    writer.WriteAttributeString("text", text);
                }
                else
                {
                    writer.WriteStartElement("Link");
                    writer.WriteAttributeString("ref", XmlConvert.ToString(j));
                }
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }
        for (int i = 0; i < parts.Count - 1; i++)
            if (parts[i].Depth > 0) Write("Node", i);
        foreach (int i in languages.Order()) Write("Language", i);
        foreach (int i in accounts.Order()) Write("Account", i);
        Write("Edition", parts.Count - 1);
        writer.WriteEndElement();
    }

    // Compare every ordered child list, including repeated handles. A matching
    // edition digest by itself would not establish readable stored structure.
    public async Task<bool> VerifyPathsAsync(NpgsqlConnection db, CancellationToken ct)
    {
        var shapes = Enumerable.Range(0, parts.Count).Where(i => parts[i].Depth > 0)
            .DistinctBy(i => Ids[i]).ToDictionary(i => Ids[i], i => parts[i].Children.Select(j => Ids[j]).ToArray());
        await using var cmd = new NpgsqlCommand(
            "SELECT entity::text,laplace_parts(path)::text[] FROM physicality WHERE entity=ANY(@ids::blake3[])", db);
        cmd.Parameters.AddWithValue("ids", shapes.Keys.ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            if (shapes.TryGetValue(r.GetString(0), out var expected) && expected.SequenceEqual(r.GetFieldValue<string[]>(1)))
                shapes.Remove(r.GetString(0));
        return shapes.Count == 0;
    }
}
