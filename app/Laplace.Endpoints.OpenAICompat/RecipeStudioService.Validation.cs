using System.Text.RegularExpressions;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed partial class RecipeStudioService
{
    private static readonly HashSet<string> KnownDirectives = new(StringComparer.Ordinal)
    {
        "name", "match", "interpreter", "grammar", "format", "product-format", "input", "like",
        "class", "witness", "lineage", "trust", "deviation",
        "tier", "names", "header", "skip", "note", "comment", "remark", "quoted", "padded", "is", "continued", "escaped",
        "empty", "trim", "levels", "split", "resolve", "records", "columns", "node", "part",
        "scope", "scope-space", "scope-misc", "scope-prefix", "scope-first", "framing", "layout-prefix",
        "remark-content", "counted-shape", "record-names", "quotes", "separator",
        "content", "key", "refer", "index", "type", "value", "relation", "dependence", "default", "unless_equal",
        "admit", "metadata", "omit", "perfcache", "own", "codepoints", "range",
        "thing", "attest", "relate", "pair", "holds", "itself", "voices", "voice", "together",
        "games", "score", "strict", "where", "when", "always", "stem", "itself-mark", "about", "line",
        "surface", "layers", "tree", "types", "keyed", "alias", "maps",
    };

    private static readonly HashSet<string> LayoutDirectives = new(StringComparer.Ordinal)
    {
        "tier", "format", "product-format", "records", "columns", "node", "part", "scope",
    };

    private static readonly HashSet<string> EphemeralPointerTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "sent_id", "row_id", "byte_offset", "line_num", "line_number", "line_no",
        "char_offset", "token_offset", "file_offset", "row_index", "record_index",
        "newdoc_id", "newpar_id", "original_sent_id",
    };

    private static readonly Regex BareIdentifierRegex = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);

    public RecipeLintResult LintRecipe(string dsl, string? filename = null)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        if (string.IsNullOrWhiteSpace(dsl))
        {
            errors.Add("Recipe DSL is empty.");
            return new RecipeLintResult(false, errors, warnings,
                new RecipeLintSummary(null, [], null, null, null, null, false, false, false, false, 0));
        }

        var trustClasses = LoadTrustClasses();
        string? name = null, grammar = null, format = null, like = null, trustClass = null;
        var matches = new List<string>();
        var declaredNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var omittedNames = new HashSet<string>(StringComparer.Ordinal);
        var keyedNames = new HashSet<string>(StringComparer.Ordinal);
        bool hasLayout = false, hasContent = false, hasThing = false, hasAttest = false;
        bool hasCuratedOnlyRule = false;
        int directives = 0;

        var lines = dsl.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++)
        {
            int lineNo = lineIdx + 1;
            var stripped = StripRecipeComment(lines[lineIdx]).Trim();
            if (stripped.Length == 0) continue;

            if (!TryTokenizeLine(stripped, out var tokens))
            {
                errors.Add($"Line {lineNo}: unterminated double quote.");
                continue;
            }
            if (tokens.Count == 0) continue;

            directives++;
            string directive = tokens[0];
            if (!KnownDirectives.Contains(directive))
                errors.Add($"Line {lineNo}: unknown directive '{directive}'.");

            if (LayoutDirectives.Contains(directive))
                hasLayout = true;

            switch (directive)
            {
                case "name":
                    if (tokens.Count < 2 || string.IsNullOrWhiteSpace(tokens[1]))
                        errors.Add($"Line {lineNo}: 'name' requires an identifier.");
                    else
                        name = tokens[1];
                    break;
                case "match":
                    if (tokens.Count < 2)
                        errors.Add($"Line {lineNo}: 'match' requires at least one glob pattern.");
                    else
                        matches.AddRange(tokens.Skip(1));
                    break;
                case "grammar":
                    if (tokens.Count < 2)
                        errors.Add($"Line {lineNo}: 'grammar' requires a grammar name.");
                    else
                        grammar = tokens[1];
                    break;
                case "format":
                    if (tokens.Count < 2)
                        errors.Add($"Line {lineNo}: 'format' requires a format name.");
                    else
                        format = tokens[1];
                    break;
                case "like":
                    if (tokens.Count < 2)
                        errors.Add($"Line {lineNo}: 'like' requires a base recipe name.");
                    else
                        like = tokens[1];
                    break;
                case "class":
                    if (tokens.Count < 2)
                    {
                        errors.Add($"Line {lineNo}: 'class' requires a trust class from manifest/trust_classes.toml.");
                    }
                    else
                    {
                        trustClass = tokens[1];
                        if (!trustClasses.Contains(trustClass, StringComparer.Ordinal))
                            errors.Add($"Line {lineNo}: unknown trust class '{trustClass}' (must be declared in manifest/trust_classes.toml).");
                    }
                    break;
                case "trust":
                case "deviation":
                    errors.Add($"Line {lineNo}: '{directive}' numeric trust override is forbidden; use 'class NAME' from manifest/trust_classes.toml.");
                    break;
                case "names":
                    foreach (var t in tokens.Skip(1))
                        declaredNames.Add(t);
                    break;
                case "content":
                    hasContent = true;
                    FlagEphemeralTokens(lineNo, directive, tokens.Skip(1), warnings);
                    break;
                case "metadata":
                    FlagEphemeralTokens(lineNo, directive, tokens.Skip(1), warnings);
                    break;
                case "omit":
                    foreach (var t in tokens.Skip(1))
                        omittedNames.Add(t);
                    break;
                case "key":
                    hasCuratedOnlyRule = true;
                    if (tokens.Count >= 3)
                    {
                        keyedNames.Add(tokens[2]);
                        if (stripped.Contains($"\"{tokens[2]}\"", StringComparison.Ordinal) && tokens[2].Contains(' ', StringComparison.Ordinal) == false)
                            warnings.Add($"Line {lineNo}: 'key' takes a field name ({tokens[2]}), not a quoted KVP wrapper literal.");
                        if (tokens[1].Equals("\"", StringComparison.Ordinal) || stripped.Contains("key \"", StringComparison.Ordinal))
                            warnings.Add($"Line {lineNo}: suspicious KVP wrapper literal in 'key' directive (Recording Law: resolve internal pointers with 'key TIER FIELD within SCOPE', never KVP wrapper keys).");
                    }
                    else
                    {
                        errors.Add($"Line {lineNo}: 'key' requires 'key TIER FIELD [within SCOPE]'.");
                    }
                    break;
                case "thing":
                    hasThing = true;
                    hasCuratedOnlyRule = true;
                    if (tokens.Count < 3)
                    {
                        errors.Add($"Line {lineNo}: 'thing' requires 'thing TIER NAME...'.");
                    }
                    else
                    {
                        for (int i = 2; i < tokens.Count; i++)
                        {
                            if (tokens[i] == "literal" && i + 1 < tokens.Count)
                            {
                                var lit = tokens[++i];
                                if (LooksLikeKvpWrapper(lit, declaredNames))
                                    warnings.Add($"Line {lineNo}: 'thing ... literal \"{lit}\"' looks like a KVP column-header/tag wrapper literal; prefer content, thing, or documented relation wording.");
                            }
                            else if (tokens[i] is "within" or "within-file" or "resolved" or "required" or "preserve" or "span" or "inclusive" or "of")
                            {
                                continue;
                            }
                            else if (tokens[i] is "matching" or "product" or "space")
                            {
                                i++;
                            }
                            else
                            {
                                FlagEphemeralToken(lineNo, directive, tokens[i], warnings);
                            }
                        }
                    }
                    break;
                case "attest":
                case "relate":
                case "pair":
                case "holds":
                case "itself":
                    hasAttest = true;
                    hasCuratedOnlyRule = true;
                    FlagEphemeralTokens(lineNo, directive, tokens.Skip(2), warnings);
                    break;
                case "line":
                    if (stripped.Contains("::", StringComparison.Ordinal))
                        hasAttest = true;
                    hasCuratedOnlyRule = true;
                    break;
                case "relation":
                    if (tokens.Count < 3)
                    {
                        errors.Add($"Line {lineNo}: 'relation' requires 'relation \"TEXT\" FIELD...'.");
                    }
                    else
                    {
                        string relText = tokens[1];
                        foreach (var field in tokens.Skip(2))
                        {
                            if (field == "{file}")
                                errors.Add($"Line {lineNo}: 'relation' may not use '{{file}}' as a field name.");
                            string bare = field.Contains('.', StringComparison.Ordinal) ? field[(field.LastIndexOf('.') + 1)..] : field;
                            if (string.Equals(relText, field, StringComparison.Ordinal) || string.Equals(relText, bare, StringComparison.Ordinal))
                                errors.Add($"Line {lineNo}: relation \"{relText}\" repeats field name '{field}' (a column/markup name is never its relation wording).");
                            else if (LooksLikeKvpWrapper(relText, declaredNames))
                                warnings.Add($"Line {lineNo}: relation \"{relText}\" looks like a raw KVP column/field identifier rather than documented natural-language relation wording.");
                            FlagEphemeralToken(lineNo, directive, field, warnings);
                        }
                    }
                    break;
                case "value":
                    if (tokens.Count < 3)
                    {
                        errors.Add($"Line {lineNo}: 'value' requires 'value LIST|- FIELD...'.");
                    }
                    else
                    {
                        foreach (var field in tokens.Skip(2))
                        {
                            if (field == "{file}")
                                errors.Add($"Line {lineNo}: 'value' may not use '{{file}}' as a field name.");
                            FlagEphemeralToken(lineNo, directive, field, warnings);
                        }
                    }
                    break;
                case "refer":
                case "type":
                case "index":
                case "surface":
                case "layers":
                case "tree":
                    hasCuratedOnlyRule = true;
                    break;
            }
        }

        // Check declared column names that look like ephemeral pointers and were neither omitted nor keyed.
        foreach (var col in declaredNames)
        {
            if (IsEphemeralPointer(col) && !omittedNames.Contains(col) && !keyedNames.Contains(col))
                warnings.Add($"Column '{col}' is an ephemeral row/byte/line offset and is neither omitted ('omit {col}') nor declared as a scoped 'key'.");
        }

        if (string.IsNullOrWhiteSpace(name))
            errors.Add("Missing required 'name <id>' declaration.");
        if (matches.Count == 0)
            errors.Add("Missing required 'match <glob/file>' declaration.");

        if (hasCuratedOnlyRule && !hasLayout && string.IsNullOrWhiteSpace(like))
            errors.Add("Curated dispositions ('thing', 'attest', 'key', 'relate', ...) require a layout ('tier ...', 'format ...', 'node ...', or 'like ...').");

        bool pureSyntaxTreeGrammar = !string.IsNullOrWhiteSpace(grammar) && !hasLayout && !hasCuratedOnlyRule && string.IsNullOrWhiteSpace(like);
        if (string.IsNullOrWhiteSpace(like) && !pureSyntaxTreeGrammar)
        {
            if (!hasContent)
                warnings.Add("Recording Law warning: no 'content' directive declared. Shared entities will not be decomposed as canonical content unless marked.");
            if (!hasThing)
                warnings.Add("Recording Law warning: no 'thing' directive declared. Records need a primary subject ('thing TIER FIELD').");
            if (!hasAttest)
                warnings.Add("Recording Law warning: no 'attest', 'relate', 'pair', or 'holds' directive declared. No semantic claims will be emitted.");
        }

        if (string.IsNullOrWhiteSpace(grammar) && string.IsNullOrWhiteSpace(format) && string.IsNullOrWhiteSpace(like) && !hasLayout)
            warnings.Add("No 'grammar', 'format', 'tier', or 'like' directive found; the engine defaults to plain UAX #29 'text'.");

        if (!string.IsNullOrWhiteSpace(filename) && matches.Count > 0)
        {
            string baseName = Path.GetFileName(filename.Trim());
            if (baseName.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) && baseName.Length > 3)
                baseName = baseName[..^3];
            if (!matches.Any(pat => GlobMatches(pat, baseName)))
                warnings.Add($"Sample filename '{Path.GetFileName(filename)}' does not match any declared 'match' pattern ({string.Join(", ", matches)}).");
        }

        return new RecipeLintResult(
            Valid: errors.Count == 0,
            Errors: errors,
            Warnings: warnings,
            Summary: new RecipeLintSummary(
                Name: name,
                Matches: matches,
                Grammar: grammar,
                Format: format,
                Like: like,
                TrustClass: trustClass,
                HasLayout: hasLayout,
                HasContent: hasContent,
                HasThing: hasThing,
                HasAttest: hasAttest,
                DirectiveCount: directives));
    }

    private static string ValidateSourceSelector(string? source)
    {
        string clean = (source ?? "").Trim();
        if (clean.Length == 0)
            throw new ArgumentException("Source name is required.", nameof(source));
        if (!SafeSourceRegex.IsMatch(clean))
            throw new ArgumentException("Source name must match [A-Za-z0-9][A-Za-z0-9._-]{0,127}.", nameof(source));
        return clean;
    }

    private static string SanitizeSampleFilename(string? filename)
    {
        string raw = (filename ?? "").Trim();
        if (raw.Length == 0 || raw.Contains("..", StringComparison.Ordinal)
            || raw.Contains('/') || raw.Contains('\\') || raw.Contains(':'))
            throw new ArgumentException("Filename must be a plain filename without path separators or '..'.", nameof(filename));

        string clean = Path.GetFileName(raw);
        if (string.IsNullOrWhiteSpace(clean) || clean is "." or ".." || clean.Length > 128
            || clean.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Filename contains invalid characters.", nameof(filename));
        return clean;
    }

    private static string StripRecipeComment(string line)
    {
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"') quoted = !quoted;
            else if (c == '#' && !quoted && (i == 0 || line[i - 1] is ' ' or '\t'))
                return line[..i];
        }
        return line;
    }

    private static bool TryTokenizeLine(string line, out List<string> tokens)
    {
        tokens = [];
        int i = 0;
        while (i < line.Length)
        {
            while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            if (i >= line.Length) break;
            if (line[i] == '"')
            {
                i++;
                int start = i;
                while (i < line.Length && line[i] != '"') i++;
                if (i >= line.Length) return false;
                tokens.Add(line[start..i]);
                i++;
            }
            else
            {
                int start = i;
                while (i < line.Length && !char.IsWhiteSpace(line[i])) i++;
                tokens.Add(line[start..i]);
            }
        }
        return true;
    }

    private static bool IsEphemeralPointer(string token)
    {
        string bare = token.Contains('.', StringComparison.Ordinal) ? token[(token.LastIndexOf('.') + 1)..] : token;
        return EphemeralPointerTokens.Contains(bare);
    }

    private static void FlagEphemeralTokens(int lineNo, string directive, IEnumerable<string> tokens, List<string> warnings)
    {
        foreach (var tok in tokens)
            FlagEphemeralToken(lineNo, directive, tok, warnings);
    }

    private static void FlagEphemeralToken(int lineNo, string directive, string token, List<string> warnings)
    {
        if (IsEphemeralPointer(token))
            warnings.Add($"Line {lineNo}: '{directive}' references ephemeral row/byte/line offset '{token}'. Use 'omit {token}' or scoped 'key TIER {token} within ...' instead of recording offset pointers.");
    }

    private static bool LooksLikeKvpWrapper(string literal, HashSet<string> declaredNames)
    {
        if (declaredNames.Contains(literal))
            return true;
        if (literal.Contains(' ', StringComparison.Ordinal))
            return false;
        return BareIdentifierRegex.IsMatch(literal) && (literal.Contains('_', StringComparison.Ordinal) || literal.Any(char.IsUpper));
    }
}
