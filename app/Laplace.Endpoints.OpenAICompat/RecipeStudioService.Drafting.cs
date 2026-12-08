using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed partial class RecipeStudioService
{
    private static readonly IReadOnlyDictionary<string, string> ExtensionGrammars =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".c"] = "c", [".h"] = "c",
            [".cc"] = "cpp", [".cpp"] = "cpp", [".cxx"] = "cpp", [".hpp"] = "cpp", [".hh"] = "cpp",
            [".cs"] = "c_sharp", [".csx"] = "c_sharp",
            [".py"] = "python", [".pyi"] = "python",
            [".js"] = "javascript", [".mjs"] = "javascript", [".cjs"] = "javascript",
            [".ts"] = "typescript", [".mts"] = "typescript",
            [".tsx"] = "tsx", [".jsx"] = "tsx",
            [".rs"] = "rust", [".go"] = "go", [".java"] = "java", [".kt"] = "kotlin",
            [".rb"] = "ruby", [".php"] = "php", [".sh"] = "bash", [".bash"] = "bash",
            [".ps1"] = "powershell", [".sql"] = "sql", [".css"] = "css", [".html"] = "html",
            [".htm"] = "html", [".xml"] = "xml", [".ttl"] = "turtle", [".nt"] = "turtle",
            [".n3"] = "turtle", [".json"] = "json", [".jsonl"] = "json", [".ndjson"] = "json",
            [".csv"] = "csv", [".tsv"] = "tsv", [".tab"] = "tsv", [".psv"] = "psv",
            [".pgn"] = "pgn", [".zig"] = "zig", [".jl"] = "julia", [".f90"] = "fortran",
            [".cu"] = "cuda", [".glsl"] = "glsl", [".hlsl"] = "hlsl", [".wgsl"] = "wgsl",
            [".ll"] = "llvm", [".mlir"] = "mlir", [".asm"] = "nasm", [".dockerfile"] = "dockerfile",
            [".cmake"] = "cmake", [".mk"] = "make",
        };

    public RecipeDraftResult DraftRecipe(string filename, string sampleText)
    {
        string cleanName = SanitizeSampleFilename(filename);
        string ext = Path.GetExtension(cleanName).ToLowerInvariant();
        string baseStem = Regex.Replace(Path.GetFileNameWithoutExtension(cleanName).ToLowerInvariant(), "[^a-z0-9-]+", "-").Trim('-');
        if (string.IsNullOrEmpty(baseStem)) baseStem = "custom-source";
        string matchPattern = string.IsNullOrEmpty(ext) ? cleanName : "*" + ext;

        string? detectedGrammar = null;
        string? detectedFormat = null;
        string draftDsl;

        if (ext is ".tsv" or ".tab" or ".psv" or ".csv")
        {
            char sep = ext == ".csv" ? ',' : ext == ".psv" ? '|' : '\t';
            string sepToken = sep == '\t' ? "\\t" : sep.ToString();
            draftDsl = DraftTabularRecipe(baseStem, matchPattern, sep, sepToken, sampleText, out detectedFormat);
        }
        else if (ext is ".jsonl" or ".ndjson")
        {
            detectedFormat = "json";
            detectedGrammar = "json";
            draftDsl = DraftJsonLinesRecipe(baseStem, matchPattern, sampleText);
        }
        else if (ext == ".json")
        {
            detectedGrammar = "json";
            draftDsl = DraftJsonObjectOrTreeRecipe(baseStem, matchPattern, sampleText, out detectedFormat);
        }
        else if (ext == ".xml")
        {
            detectedFormat = "xml";
            detectedGrammar = "xml";
            draftDsl = DraftXmlRecipe(baseStem, matchPattern, sampleText);
        }
        else if (ext == ".pgn")
        {
            detectedGrammar = "pgn";
            draftDsl = $"name {baseStem}\nmatch {matchPattern}\nclass StructuredCorpus\ngrammar pgn\nrecords played\n";
        }
        else if (ext == ".conllu")
        {
            detectedFormat = "conllu";
            detectedGrammar = "conllu";
            draftDsl = $"name {baseStem}\nmatch {matchPattern}\nlike conllu\n";
        }
        else if (ExtensionGrammars.TryGetValue(ext, out var mappedGrammar))
        {
            detectedGrammar = mappedGrammar;
            draftDsl = $"name {baseStem}\nmatch {matchPattern}\nclass UserCuratedResource\ngrammar {mappedGrammar}\n";
        }
        else if (LooksTabSeparated(sampleText))
        {
            draftDsl = DraftTabularRecipe(baseStem, matchPattern, '\t', "\\t", sampleText, out detectedFormat);
        }
        else if (LooksLikeJsonLines(sampleText))
        {
            detectedFormat = "json";
            detectedGrammar = "json";
            draftDsl = DraftJsonLinesRecipe(baseStem, matchPattern, sampleText);
        }
        else
        {
            detectedGrammar = "text";
            draftDsl = $"name {baseStem}\nmatch {matchPattern}\nclass UserCuratedResource\ngrammar text\n";
        }

        var lint = LintRecipe(draftDsl, cleanName);
        return new RecipeDraftResult(
            Object: "recipe_studio.draft",
            Filename: cleanName,
            RecipeDsl: draftDsl,
            Grammar: detectedGrammar,
            Format: detectedFormat,
            Lint: lint);
    }

    private string DraftTabularRecipe(
        string recipeName,
        string matchPattern,
        char separator,
        string sepToken,
        string sampleText,
        out string? format)
    {
        format = null;
        var lines = sampleText.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l.TrimStart().StartsWith('#'))
            .Take(6)
            .ToArray();

        if (lines.Length == 0)
        {
            return $"name {recipeName}\nmatch {matchPattern}\ngrammar {(separator == ',' ? "csv" : "tsv")}\n";
        }

        var firstRow = SplitTabularLine(lines[0], separator);
        bool hasHeader = lines.Length > 1 && firstRow.Count >= 2 && firstRow.All(IsValidHeaderName);
        var columns = hasHeader
            ? firstRow.Select(SanitizeFieldToken).ToList()
            : Enumerable.Range(1, firstRow.Count).Select(i => $"col_{i}").ToList();

        var omitted = columns.Where(IsEphemeralPointer).ToList();
        var usable = columns.Where(c => !IsEphemeralPointer(c)).ToList();
        if (usable.Count == 0)
            usable = [.. columns];

        string subject = usable[0];
        var attributes = usable.Skip(1).ToList();
        bool hasQuotes = lines.Any(l => l.Contains('"', StringComparison.Ordinal));

        var sb = new StringBuilder();
        sb.AppendLine($"name {recipeName}");
        sb.AppendLine($"match {matchPattern}");
        sb.AppendLine();
        sb.AppendLine("tier row by \\n");
        if (hasHeader) sb.AppendLine("header");
        else sb.AppendLine("names " + string.Join(' ', columns.Select(QuoteIfSpaced)));
        if (hasQuotes) sb.AppendLine("quoted");
        sb.AppendLine($"tier field by {sepToken}");
        sb.AppendLine();
        sb.AppendLine($"thing row {QuoteIfSpaced(subject)}");
        sb.AppendLine("content " + string.Join(' ', usable.Select(QuoteIfSpaced)));
        if (omitted.Count > 0)
            sb.AppendLine("omit " + string.Join(' ', omitted.Select(QuoteIfSpaced)));

        foreach (var attr in attributes)
        {
            if (IsCategoricalHint(attr))
                sb.AppendLine($"value - {QuoteIfSpaced(attr)}");
            else
                sb.AppendLine($"relation \"documented {HumanizeColumn(attr)} of the record\" {QuoteIfSpaced(attr)}");
        }
        if (attributes.Count > 0)
            sb.AppendLine("attest row " + string.Join(' ', attributes.Select(QuoteIfSpaced)));

        return sb.ToString();
    }

    private static string DraftJsonLinesRecipe(string recipeName, string matchPattern, string sampleText)
    {
        var keys = new List<string>();
        foreach (var raw in sampleText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var trimmed = raw.Trim();
            if (trimmed.Length == 0 || !trimmed.StartsWith('{')) continue;
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in doc.RootElement.EnumerateObject())
                        keys.Add(prop.Name);
                    break;
                }
            }
            catch (JsonException) { }
        }

        if (keys.Count == 0)
            return $"name {recipeName}\nmatch {matchPattern}\nclass UserCuratedResource\ngrammar json\n";

        var omitted = keys.Where(IsEphemeralPointer).ToList();
        var usable = keys.Where(k => !IsEphemeralPointer(k)).ToList();
        if (usable.Count == 0) usable = [.. keys];
        string subject = usable.FirstOrDefault(k => k is "name" or "title" or "term" or "word" or "subject" or "lemma" or "label" or "id") ?? usable[0];
        var attrs = usable.Where(k => !string.Equals(k, subject, StringComparison.Ordinal)).ToList();

        var sb = new StringBuilder();
        sb.AppendLine($"name {recipeName}");
        sb.AppendLine($"match {matchPattern}");
        sb.AppendLine("format json");
        sb.AppendLine("tier record by \\n");
        sb.AppendLine();
        sb.AppendLine($"thing record {QuoteIfSpaced(subject)}");
        if (omitted.Count > 0)
            sb.AppendLine("omit " + string.Join(' ', omitted.Select(QuoteIfSpaced)));
        sb.AppendLine("content *");
        foreach (var attr in attrs)
        {
            if (IsCategoricalHint(attr))
                sb.AppendLine($"value - {QuoteIfSpaced(attr)}");
            else
                sb.AppendLine($"relation \"documented {HumanizeColumn(attr)} of the entry\" {QuoteIfSpaced(attr)}");
        }
        if (attrs.Count > 0)
            sb.AppendLine("attest record " + string.Join(' ', attrs.Select(QuoteIfSpaced)));
        return sb.ToString();
    }

    private static string DraftJsonObjectOrTreeRecipe(string recipeName, string matchPattern, string sampleText, out string? format)
    {
        format = null;
        if (LooksLikeJsonLines(sampleText))
        {
            format = "json";
            return DraftJsonLinesRecipe(recipeName, matchPattern, sampleText);
        }
        return $"name {recipeName}\nmatch {matchPattern}\nclass UserCuratedResource\ngrammar json\n";
    }

    private static string DraftXmlRecipe(string recipeName, string matchPattern, string sampleText)
    {
        string? recordElement = null;
        var childNames = new List<string>();
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreComments = true, IgnoreWhitespace = true };
            using var sr = new StringReader(sampleText);
            using var reader = XmlReader.Create(sr, settings);
            int rootDepth = -1;
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element) continue;
                if (rootDepth < 0) { rootDepth = reader.Depth; continue; }
                if (recordElement is null && reader.Depth == rootDepth + 1)
                {
                    recordElement = reader.Name;
                    for (int i = 0; i < reader.AttributeCount; i++)
                    {
                        reader.MoveToAttribute(i);
                        if (!reader.Name.StartsWith("xmlns", StringComparison.Ordinal))
                            childNames.Add(reader.Name);
                    }
                    reader.MoveToElement();
                }
                else if (recordElement is not null && reader.Depth == rootDepth + 2 && !childNames.Contains(reader.Name))
                {
                    childNames.Add(reader.Name);
                }
            }
        }
        catch (XmlException) { }

        if (recordElement is null || childNames.Count == 0)
            return $"name {recipeName}\nmatch {matchPattern}\nclass UserCuratedResource\ngrammar xml\n";

        var omitted = childNames.Where(IsEphemeralPointer).ToList();
        var usable = childNames.Where(c => !IsEphemeralPointer(c)).ToList();
        if (usable.Count == 0) usable = [.. childNames];
        string subject = usable[0];
        var attrs = usable.Skip(1).ToList();

        var sb = new StringBuilder();
        sb.AppendLine($"name {recipeName}");
        sb.AppendLine($"match {matchPattern}");
        sb.AppendLine("format xml");
        sb.AppendLine($"records {recordElement}");
        sb.AppendLine();
        sb.AppendLine($"thing {recordElement} {QuoteIfSpaced(subject)}");
        if (omitted.Count > 0)
            sb.AppendLine("omit " + string.Join(' ', omitted.Select(QuoteIfSpaced)));
        sb.AppendLine("content " + string.Join(' ', usable.Select(QuoteIfSpaced)));
        foreach (var attr in attrs)
            sb.AppendLine($"relation \"documented {HumanizeColumn(attr)} of the entry\" {QuoteIfSpaced(attr)}");
        if (attrs.Count > 0)
            sb.AppendLine($"attest {recordElement} " + string.Join(' ', attrs.Select(QuoteIfSpaced)));
        return sb.ToString();
    }

    private static bool LooksTabSeparated(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(4).ToArray();
        return lines.Length > 0 && lines.All(l => l.Contains('\t'));
    }

    private static bool LooksLikeJsonLines(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .Take(3)
            .ToArray();
        return lines.Length > 0 && lines.All(l => l.StartsWith('{') && l.EndsWith('}'));
    }

    private static List<string> SplitTabularLine(string line, char sep)
    {
        var cells = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (c == sep && !inQuotes)
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }
        cells.Add(current.ToString().Trim());
        return cells;
    }

    private static bool IsValidHeaderName(string cell)
    {
        if (string.IsNullOrWhiteSpace(cell) || cell.Length > 48) return false;
        return char.IsLetter(cell[0]) && !cell.Any(char.IsControl);
    }

    private static string SanitizeFieldToken(string raw)
    {
        string cleaned = raw.Trim().Replace('"', '\'');
        return string.IsNullOrEmpty(cleaned) ? "field" : cleaned;
    }

    private static string QuoteIfSpaced(string token)
        => token.Contains(' ', StringComparison.Ordinal) ? $"\"{token}\"" : token;

    private static bool IsCategoricalHint(string field)
    {
        string lower = field.ToLowerInvariant();
        return lower is "pos" or "upos" or "lang" or "language" or "type" or "scope" or "category" or "label" or "tag" or "status";
    }

    private static string HumanizeColumn(string col)
        => Regex.Replace(col.Replace('_', ' ').Replace('-', ' '), @"([a-z])([A-Z])", "$1 $2").Trim().ToLowerInvariant();
}
