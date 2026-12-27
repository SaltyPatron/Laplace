using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Laplace.Engine.Core;

namespace Laplace.Chess.Service;

public sealed record ChessFideLinkWriteResult(
    string FideId,
    string Provider,
    string Username,
    string RootDirectory,
    string FilePath,
    bool Changed);

public sealed record ChessLinkedAccount(string Site, string User, bool Conflict);

public sealed class ChessFideLinkEntry
{
    public string FideId { get; set; } = "";

    // Derived from all source rows. Never write the merged index back to a source file.
    [JsonIgnore]
    public List<ChessLinkedAccount> Accounts { get; } = [];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ChessCom { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Lichess { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Alias { get; set; }
}

public sealed class ChessFideLinkDocument
{
    public List<ChessFideLinkEntry> Links { get; set; } = [];
}

/// <summary>
/// Thread-safe, atomic writer for curated FIDE-to-provider player identity links at
/// <c>$LAPLACE_DATA/Games/Chess/fide/links/player-links.json</c>.
/// Curated links are strictly an admin corpus operation witnessed by
/// <c>Laplace Curated Chess</c> at <c>AcademicCurated</c>.
/// </summary>
public static class ChessFideLinkStore
{
    public const string FileName = "player-links.json";
    private static readonly SemaphoreSlim WriteGate = new(1, 1);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions ReadJson = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };
    private static readonly JsonSerializerOptions WriteJson = new()
    {
        WriteIndented = true,
    };

    public static string ResolveLinksDirectory(string? dataRootOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(dataRootOverride))
            return Path.GetFullPath(Path.Combine(dataRootOverride.Trim(), "Games", "Chess", "fide", "links"));

        return ChessLabPaths.ResolveWritableChessStateDir("LAPLACE_FIDE_LINKS_DIR", "fide", "links");
    }

    public static string ValidateFideId(string? fideId)
    {
        var trimmed = (fideId ?? "").Trim();
        if (trimmed.Length is < 4 or > 12 || !trimmed.All(char.IsAsciiDigit))
            throw new ArgumentException("fide_id must be 4 to 12 ASCII digits.", nameof(fideId));
        return trimmed;
    }

    public static string ValidateProvider(string? provider, bool allowAliases = false)
    {
        var normalized = (provider ?? "").Trim().ToLowerInvariant();
        if (allowAliases && normalized is "chess.com" or "chess")
            normalized = "chesscom";
        return normalized switch
        {
            "chesscom" or "lichess" or "fide" => normalized,
            _ => throw new ArgumentException("provider must be one of 'chesscom', 'lichess', or 'fide'.", nameof(provider)),
        };
    }

    public static string ValidateUsername(string? username)
    {
        var trimmed = (username ?? "").Trim();
        if (trimmed.Length == 0)
            throw new ArgumentException("username is required.", nameof(username));
        if (trimmed.Length > 256)
            throw new ArgumentException("username must be at most 256 characters.", nameof(username));
        if (trimmed.Any(char.IsControl))
            throw new ArgumentException("username must not contain control characters.", nameof(username));
        return trimmed;
    }

    private sealed record CachedLinksIndex(
        string Directory,
        string Stamp,
        IReadOnlyDictionary<string, ChessFideLinkEntry> ByFideId,
        IReadOnlyDictionary<string, HashSet<string>> FideIdByChessCom,
        IReadOnlyDictionary<string, HashSet<string>> FideIdByLichess);

    private static readonly object CacheGate = new();
    private static CachedLinksIndex? _cachedIndex;

    public static async Task<IReadOnlyDictionary<string, ChessFideLinkEntry>> ReadAllByFideIdAsync(
        string? linksDirectoryOverride = null,
        CancellationToken ct = default)
    {
        var index = await LoadIndexAsync(linksDirectoryOverride, ct).ConfigureAwait(false);
        return index.ByFideId;
    }

    public static async Task<string?> FindFideIdByHandleAsync(
        string provider,
        string username,
        string? linksDirectoryOverride = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username)) return null;
        string normalizedProvider = ValidateProvider(provider, allowAliases: true);
        var index = await LoadIndexAsync(linksDirectoryOverride, ct).ConfigureAwait(false);
        return Resolve(index, normalizedProvider, username.Trim());
    }

    private static string? Resolve(CachedLinksIndex index, string site, string handle)
    {
        var ids = site switch
        {
            "chesscom" => index.FideIdByChessCom.GetValueOrDefault(handle),
            "lichess" => index.FideIdByLichess.GetValueOrDefault(handle),
            _ => null,
        };
        if (ids is null) return null;
        if (ids.Count != 1)
            throw new ArgumentException($"The {site} account has conflicting FIDE IDs. Resolve the identity before linking or importing.");
        return ids.Single();
    }

    public static async Task ValidateAccountAsync(string site, string user, string fideId, bool requireLink,
        CancellationToken ct, string? linksDirectoryOverride = null)
    {
        string provider = ValidateProvider(site, allowAliases: true);
        if (provider == "fide") throw new ArgumentException("Choose an online account provider.");
        string expected = ValidateFideId(fideId);
        var index = await LoadIndexAsync(linksDirectoryOverride, ct).ConfigureAwait(false);
        string? owner = Resolve(index, provider, ValidateUsername(user));
        if (owner is null && requireLink)
            throw new ArgumentException("The selected account is absent from the current FIDE link sources. Review its identity.");
        if (owner is not null && owner != expected)
            throw new ArgumentException("The selected account belongs to another FIDE ID in the current link sources. Review its identity.");
    }

    private static async Task<CachedLinksIndex> LoadIndexAsync(string? linksDirectoryOverride, CancellationToken ct)
    {
        string rootDir = !string.IsNullOrWhiteSpace(linksDirectoryOverride)
            ? Path.GetFullPath(linksDirectoryOverride.Trim())
            : ResolveLinksDirectory();

        if (!Directory.Exists(rootDir))
        {
            return new CachedLinksIndex(
                rootDir, "",
                new Dictionary<string, ChessFideLinkEntry>(StringComparer.Ordinal),
                new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase));
        }

        var files = Directory.EnumerateFiles(rootDir, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(static f => string.Equals(Path.GetFileName(f), FileName, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(static f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var stampBuilder = new StringBuilder();
        foreach (var f in files)
        {
            var info = new FileInfo(f);
            stampBuilder.Append(info.Name).Append('|').Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append(';');
        }
        string stamp = stampBuilder.ToString();

        lock (CacheGate)
        {
            if (_cachedIndex is { } cached
                && string.Equals(cached.Directory, rootDir, StringComparison.OrdinalIgnoreCase)
                && string.Equals(cached.Stamp, stamp, StringComparison.Ordinal))
            {
                return cached;
            }
        }

        var byFide = new Dictionary<string, ChessFideLinkEntry>(StringComparer.Ordinal);
        var byChessCom = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var byLichess = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        static void IndexAccount(Dictionary<string, HashSet<string>> owners, ChessFideLinkEntry player,
            string site, string handle)
        {
            if (!owners.TryGetValue(handle, out var ids))
                owners.Add(handle, ids = new HashSet<string>(StringComparer.Ordinal));
            if (ids.Add(player.FideId)) player.Accounts.Add(new ChessLinkedAccount(site, handle, false));
        }

        // Non-curated files (e.g. wikidata-fide-links.json) load first and keep their primary (first/preferred)
        // handle per FIDE ID while indexing every alias handle; player-links.json loads last and overrides.
        foreach (var file in files)
        {
            bool isCuratedOverride = string.Equals(Path.GetFileName(file), FileName, StringComparison.OrdinalIgnoreCase);
            var doc = await ReadDocumentAsync(file, ct).ConfigureAwait(false);
            foreach (var entry in doc.Links)
            {
                if (!byFide.TryGetValue(entry.FideId, out var merged))
                {
                    merged = new ChessFideLinkEntry { FideId = entry.FideId };
                    byFide[entry.FideId] = merged;
                }
                if (!string.IsNullOrWhiteSpace(entry.ChessCom))
                {
                    if (isCuratedOverride || string.IsNullOrWhiteSpace(merged.ChessCom))
                        merged.ChessCom = entry.ChessCom;
                    IndexAccount(byChessCom, merged, "chesscom", entry.ChessCom);
                }
                if (!string.IsNullOrWhiteSpace(entry.Lichess))
                {
                    if (isCuratedOverride || string.IsNullOrWhiteSpace(merged.Lichess))
                        merged.Lichess = entry.Lichess;
                    IndexAccount(byLichess, merged, "lichess", entry.Lichess);
                }
                if (!string.IsNullOrWhiteSpace(entry.Alias) && (isCuratedOverride || string.IsNullOrWhiteSpace(merged.Alias)))
                {
                    merged.Alias = entry.Alias;
                }
            }
        }

        foreach (var entry in byFide.Values)
        {
            for (int i = 0; i < entry.Accounts.Count; i++)
            {
                var account = entry.Accounts[i];
                var owners = account.Site == "chesscom" ? byChessCom : byLichess;
                if (owners[account.User].Count > 1) entry.Accounts[i] = account with { Conflict = true };
            }
        }

        var built = new CachedLinksIndex(rootDir, stamp, byFide, byChessCom, byLichess);
        lock (CacheGate)
        {
            _cachedIndex = built;
        }
        return built;
    }

    public static async Task<ChessFideLinkWriteResult> UpsertAsync(
        string? fideId,
        string? provider,
        string? username,
        string? linksDirectoryOverride = null,
        bool allowProviderAliases = false,
        CancellationToken ct = default)
    {
        string cleanFideId = ValidateFideId(fideId);
        string cleanProvider = ValidateProvider(provider, allowProviderAliases);
        string cleanUsername = ValidateUsername(username);

        string rootDir = !string.IsNullOrWhiteSpace(linksDirectoryOverride)
            ? Path.GetFullPath(linksDirectoryOverride.Trim())
            : ResolveLinksDirectory();
        string filePath = Path.Combine(rootDir, FileName);

        await WriteGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (cleanProvider != "fide")
                await ValidateAccountAsync(cleanProvider, cleanUsername, cleanFideId, false, ct, rootDir).ConfigureAwait(false);
            Directory.CreateDirectory(rootDir);
            ChessFideLinkDocument doc = await ReadDocumentAsync(filePath, ct).ConfigureAwait(false);
            bool changed = UpsertEntry(doc.Links, cleanFideId, cleanProvider, cleanUsername);

            if (changed || !File.Exists(filePath))
            {
                string serialized = JsonSerializer.Serialize(doc, WriteJson) + "\n";
                string tempPath = Path.Combine(rootDir, $"{FileName}.{Guid.NewGuid():N}.tmp");
                try
                {
                    await File.WriteAllTextAsync(tempPath, serialized, Utf8NoBom, ct).ConfigureAwait(false);
                    File.Move(tempPath, filePath, overwrite: true);
                    lock (CacheGate) _cachedIndex = null;
                }
                catch
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                    throw;
                }
            }

            return new ChessFideLinkWriteResult(
                cleanFideId,
                cleanProvider,
                cleanUsername,
                rootDir,
                filePath,
                changed);
        }
        finally
        {
            WriteGate.Release();
        }
    }

    private static async Task<ChessFideLinkDocument> ReadDocumentAsync(string filePath, CancellationToken ct)
    {
        if (!File.Exists(filePath))
            return new ChessFideLinkDocument();

        string raw = await File.ReadAllTextAsync(filePath, Utf8NoBom, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw))
            return new ChessFideLinkDocument();

        var parsed = JsonSerializer.Deserialize<ChessFideLinkDocument>(raw, ReadJson);
        if (parsed?.Links is null)
            return new ChessFideLinkDocument();

        // Normalize existing entries cleanly without dropping valid data.
        var clean = new List<ChessFideLinkEntry>(parsed.Links.Count);
        foreach (var entry in parsed.Links)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.FideId))
                continue;
            clean.Add(new ChessFideLinkEntry
            {
                FideId = entry.FideId.Trim(),
                ChessCom = string.IsNullOrWhiteSpace(entry.ChessCom) ? null : entry.ChessCom.Trim(),
                Lichess = string.IsNullOrWhiteSpace(entry.Lichess) ? null : entry.Lichess.Trim(),
                Alias = string.IsNullOrWhiteSpace(entry.Alias) ? null : entry.Alias.Trim(),
            });
        }
        return new ChessFideLinkDocument { Links = clean };
    }

    private static bool UpsertEntry(List<ChessFideLinkEntry> links, string fideId, string provider, string username)
    {
        // Idempotent check: exact (FideId, provider, username) already present.
        foreach (var entry in links)
        {
            if (!string.Equals(entry.FideId, fideId, StringComparison.Ordinal))
                continue;
            if (string.Equals(GetField(entry, provider), username, StringComparison.Ordinal))
                return false;
        }

        // Fill an empty provider slot on an existing entry for the same FideId when available.
        foreach (var entry in links)
        {
            if (!string.Equals(entry.FideId, fideId, StringComparison.Ordinal))
                continue;
            if (GetField(entry, provider) is null)
            {
                SetField(entry, provider, username);
                return true;
            }
        }

        // Otherwise append a new entry preserving all existing links.
        var added = new ChessFideLinkEntry { FideId = fideId };
        SetField(added, provider, username);
        links.Add(added);
        return true;
    }

    private static string? GetField(ChessFideLinkEntry entry, string provider) => provider switch
    {
        "chesscom" => entry.ChessCom,
        "lichess" => entry.Lichess,
        "fide" => entry.Alias,
        _ => null,
    };

    private static void SetField(ChessFideLinkEntry entry, string provider, string value)
    {
        switch (provider)
        {
            case "chesscom": entry.ChessCom = value; break;
            case "lichess": entry.Lichess = value; break;
            case "fide": entry.Alias = value; break;
        }
    }
}
