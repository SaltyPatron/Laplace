using System.Text.Json;
using Laplace.Engine.Core;

namespace Laplace.Data.Writer;

public sealed record ManuscriptNode(string Id, ManuscriptNode[] Children);
public sealed class ManuscriptTree(WriterRuntime runtime)
{
    private sealed record Node(string? Text, Node[] Children, int Depth)
    {
        public string Id { get; set; } = "";
        public ManuscriptNode Render() => new(Id, Children.Select(n => n.Render()).ToArray());
    }

    // Native deterministic BLAKE3/UAX #29 content IDs computed locally with zero DB trips.
    public Task<ManuscriptNode> ComposeAsync(JsonElement tree, CancellationToken ct)
    {
        _ = runtime;
        ct.ThrowIfCancellationRequested();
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
        var hashes = new Dictionary<Node, Hash128>(nodes.Count);
        foreach (var level in nodes.GroupBy(n => n.Depth).OrderBy(g => g.Key))
        {
            foreach (var item in level)
            {
                Hash128 h = level.Key == 0
                    ? Hash128.Text(item.Text!)
                    : Hash128.Merkle(0, item.Children.Select(c => hashes[c]).ToArray());
                hashes[item] = h;
                item.Id = h.ToHex();
            }
        }
        return Task.FromResult(root.Render());
    }
}
