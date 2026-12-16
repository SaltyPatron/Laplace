using System.Text.Json;
using Npgsql;

namespace Laplace.Data.Writer;

public sealed record ManuscriptNode(string Id, ManuscriptNode[] Children);
public sealed class ManuscriptTree(WriterRuntime runtime)
{
    private sealed record Node(string? Text, Node[] Children, int Depth)
    {
        public string Id { get; set; } = "";
        public ManuscriptNode Render() => new(Id, Children.Select(n => n.Render()).ToArray());
    }

    // PostgreSQL computes all content IDs. Batch siblings together, preserving order and repetitions.
    public async Task<ManuscriptNode> ComposeAsync(JsonElement tree, CancellationToken ct)
    {
        var nodes = new List<Node>();
        int size = 0;
        Node Read(JsonElement value, int nesting)
        {
            if (nesting > 10 || nodes.Count >= 24000) throw new ArgumentException();
            if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text && !text.Contains('\0'))
            {
                size += text.Length;
                if (size > 750000) throw new ArgumentException();
                var leaf = new Node(text, [], 0);
                nodes.Add(leaf);
                return leaf;
            }
            if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0) throw new ArgumentException();
            var parts = value.EnumerateArray().Select(x => Read(x, nesting + 1)).ToArray();
            var node = new Node(null, parts, parts.Max(x => x.Depth) + 1);
            nodes.Add(node);
            return node;
        }
        var root = Read(tree, 0);
        await using var db = await runtime.Open(ct);
        foreach (var level in nodes.GroupBy(n => n.Depth).OrderBy(g => g.Key))
        {
            var items = level.ToArray();
            var input = items.Select(x => x.Text ?? string.Join(',', x.Children.Select(c => c.Id))).ToArray();
            var sql = level.Key == 0
                ? "SELECT laplace_text_id(v)::text FROM unnest(@items) WITH ORDINALITY AS src(v,n) ORDER BY n"
                : "SELECT laplace_compose(string_to_array(v,',')::blake3[])::text FROM unnest(@items) WITH ORDINALITY AS src(v,n) ORDER BY n";
            await using var cmd = new NpgsqlCommand(sql, db);
            cmd.Parameters.AddWithValue("items", input);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            foreach (var item in items)
            {
                if (!await reader.ReadAsync(ct) || reader.IsDBNull(0)) throw new ArgumentException();
                item.Id = reader.GetString(0);
            }
        }
        return root.Render();
    }
}
