using System.Globalization;
using Npgsql;

namespace Laplace.Data.Writer;

public sealed record LibraryEntry(Guid Project, string Witness, string Root, string Title);

internal sealed partial class EditionReader
{
    // Follow only the editor projection of a root attested by the scoped witness.
    // Text and structural nodes are fetched separately in batches at each depth.
    public async Task<object?> SourceAsync(EditionReceipt edition, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var testimony = await EditionStore.ReadAsync(db, [edition.Root], edition.Witness, ct);
        if (!testimony.Any(r => r.Claim == edition.Root && r.Occurrences > 0 && r.Score == 1)) throw new InvalidDataException();
        await LoadAsync([edition.Root], false, ct);
        var header = Parts(edition.Root)[0];
        await LoadAsync([header], false, ct);
        var projection = Parts(header)[^1];
        await LoadAsync([projection], false, ct);
        if (Parts(projection) is not [var version, var root]) throw new InvalidDataException();
        await LoadAsync([version], true, ct);
        if (Text(version) != "editor v1") throw new InvalidDataException();
        HashSet<string> visited = [];
        HashSet<string> level = [root];
        int edges = 0;
        for (int depth = 0; level.Count > 0; depth++)
        {
            if (depth > 24 || visited.Count + level.Count > 50000) throw new InvalidDataException();
            await LoadAsync(level, false, ct);
            await LoadAsync(level.Select(id => Parts(id)[0]), true, ct);
            visited.UnionWith(level);
            HashSet<string> next = [], leaves = [];
            foreach (var id in level)
            {
                var p = Parts(id);
                edges += p.Length;
                if (edges > 200000) throw new InvalidDataException();
                switch (Text(p[0]))
                {
                    case "string" or "literal" when p.Length == 2: leaves.Add(p[1]); break;
                    case "list": next.UnionWith(p.Skip(1)); break;
                    case "record" when p.Length % 2 == 1:
                        for (int i = 1; i < p.Length; i += 2)
                        {
                            leaves.Add(p[i]);
                            next.Add(p[i + 1]);
                        }
                        break;
                    default: throw new InvalidDataException();
                }
            }
            await LoadAsync(leaves, true, ct);
            next.ExceptWith(visited);
            level = next;
        }
        int remaining = 200000, characters = 4000000;
        string Read(string id)
        {
            var text = Text(id);
            if ((characters -= text.Length) < 0) throw new InvalidDataException();
            return text;
        }
        object? Restore(string id, int depth)
        {
            if (--remaining < 0 || depth > 24) throw new InvalidDataException();
            var p = Parts(id);
            switch (Text(p[0]))
            {
                case "record":
                    var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
                    for (int i = 1; i < p.Length; i += 2)
                        if (!fields.TryAdd(Read(p[i]), Restore(p[i + 1], depth + 1))) throw new InvalidDataException();
                    return fields;
                case "list": return p.Skip(1).Select(k => Restore(k, depth + 1)).ToArray();
                case "string": return Read(p[1]);
                case "literal": return Read(p[1]) switch
                {
                    "empty" => "",
                    "null" => null,
                    "true" => true,
                    "false" => false,
                    "list" => Array.Empty<object>(),
                    "record" => new Dictionary<string, object?>(),
                    var number when double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) => n,
                    _ => throw new InvalidDataException()
                };
                default: throw new InvalidDataException();
            }
        }
        return Restore(root, 0);
    }
}
