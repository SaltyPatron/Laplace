using Laplace.Engine.Core;

namespace Laplace.Data.Writer;

public sealed record WriterChoice(string Label, string Id, string[] Parts, string Detail);

// Slot labels are those of the selected installation. A proposed ISO spelling
// from the local source must also be witnessed in the current database.
public sealed class WriterCatalog(WriterRuntime runtime, EditionStore editions)
{
    private readonly string? manifest = runtime.Manifest;
    private readonly string? names = runtime.IsoNames;

    public async Task<WriterChoice[]> OptionsAsync(string list, string term, CancellationToken ct)
    {
        if (list == "sense") return Senses(term, ct);
        if (list is not ("language" or "upos" or "deprel" or "vnrole" or "lexfile" or "fnframe"))
            throw new ArgumentException("Unknown Laplace list.");
        if (manifest is null) throw new IOException("Laplace manifest missing.");
        var slots = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(Path.Combine(manifest, "slots", list + ".tsv")))
        {
            var fields = line.Split('\t', 4);
            if (fields.Length == 4 && fields[2] == "live") slots[fields[3]] = fields[1];
        }
        if (list != "language")
            return slots.Where(p => p.Key.Contains(term, StringComparison.OrdinalIgnoreCase))
                .Select(p => new WriterChoice(p.Key, p.Value, [p.Key], list)).Take(64).ToArray();
        if (string.IsNullOrWhiteSpace(term)) return [];
        if (names is null) throw new IOException("Local ISO names missing.");
        var candidates = File.ReadLines(names).Skip(1).Select(line => line.Split('\t'))
            .Where(row => row.Length >= 2 && slots.ContainsKey(row[0]) &&
                (row[1].StartsWith(term, StringComparison.OrdinalIgnoreCase) || row[0].StartsWith(term, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(row => row[1].Equals(term, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(row => row[0].Equals(term, StringComparison.OrdinalIgnoreCase))
            .ThenBy(row => row[1], StringComparer.Ordinal).Take(18).ToArray();
        if (candidates.Length == 0) return [];
        var links = await editions.LanguagesAsync(candidates.Select(row => row[1]).Distinct().ToArray(), ct);
        return candidates.Where(row => links[row[1]].Contains(row[0]))
            .Select(row => new WriterChoice(row[1], slots[row[0]], [row[0]], row[0])).ToArray();
    }

    private WriterChoice[] Senses(string term, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(term)) return [];
        var senses = runtime.Reader.LexicalSenses(Hash128.Text(term), 24, true, null, ct);
        var values = new List<WriterChoice>();
        foreach (var sense in senses)
        {
            if (sense.Arity != 3) continue;
            string[] parts = [sense.Lemma.Text, sense.Language.Text, sense.Synset.Text];
            if (parts.Any(string.IsNullOrEmpty)) continue;
            values.Add(new(string.Join(" · ", parts), sense.SenseIdHex, parts, sense.SynsetLabel));
        }
        return values.DistinctBy(x => x.Id).ToArray();
    }
}
