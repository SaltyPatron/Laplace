using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Laplace.Engine.Core;

namespace Laplace.Chess.Service;

/// <summary>
/// Reads FIDE's first-party combined rating artifact. Search and roster discovery
/// belong to the published player estate; profile HTML is enrichment for a selected
/// identity, not the authority for discovering whether the identity exists.
///
/// Native code owns the deterministic projection from the provider's repeated XML
/// records. This class streams the compressed estate, bounds batches, and maps those
/// projected byte spans into the chess domain. The successful projection is persisted
/// as derived provider state so interactive reads never have to rebuild the publication
/// merely because the API process restarted.
/// </summary>
public static class FideRatingList
{
    internal const string XmlArchiveUrl = "https://ratings.fide.com/download/players_list_xml.zip";
    private const long MaxArchiveBytes = 128L * 1024 * 1024;
    private const long MaxXmlBytes = 1024L * 1024 * 1024;

    // Projection batches are physical work units only. Keep them small enough that several
    // independent native grammar parses can run concurrently without retaining the expanded
    // publication in memory. The source order is restored by batch ordinal after projection.
    private const int MaxPlayersPerGrammarBatch = 4096;
    private const int MaxGrammarBatchBytes = 8 * 1024 * 1024;
    private const int MaxProjectionWorkers = 8;

    private static readonly TimeSpan RefreshAfter = TimeSpan.FromHours(6);
    private static readonly SemaphoreSlim EstateGate = new(1, 1);
    private static readonly object RefreshSync = new();
    private static readonly HttpClient Http = CreateClient();

    private static ReadOnlySpan<byte> PlayerOpenTag => "<player>"u8;
    private static ReadOnlySpan<byte> PlayerCloseTag => "</player>"u8;

    private static Player[]? _players;
    private static FideRatingIndex? _index;
    private static DateTimeOffset _playersFetchedAt;
    private static Task? _refreshTask;
    private static string? _lastRefreshError;

    internal sealed record Player(
        string FideId,
        string Name,
        string Federation,
        string Sex,
        string Title,
        int Standard,
        int Rapid,
        int Blitz,
        int BirthYear,
        string Flag);

    /// <summary>
    /// Deduplicate low-cardinality repeated string fields (federation, sex, title, flag) across
    /// ~1.5M+ FIDE records so Gen2 does not retain millions of duplicate short string instances.
    /// </summary>
    internal static Player[] InternSharedFields(Player[] players)
    {
        var pool = new Dictionary<string, string>(512, StringComparer.Ordinal) { [""] = "" };
        string Intern(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (pool.TryGetValue(s, out var existing)) return existing;
            if (pool.Count < 4096) pool.Add(s, s);
            return s;
        }

        for (int i = 0; i < players.Length; i++)
        {
            var p = players[i];
            string fed = Intern(p.Federation);
            string sex = Intern(p.Sex);
            string title = Intern(p.Title);
            string flag = Intern(p.Flag);
            if (!ReferenceEquals(fed, p.Federation) || !ReferenceEquals(sex, p.Sex)
                || !ReferenceEquals(title, p.Title) || !ReferenceEquals(flag, p.Flag))
            {
                players[i] = p with { Federation = fed, Sex = sex, Title = title, Flag = flag };
            }
        }
        return players;
    }

    public static async Task<IReadOnlyList<FidePlayerCandidate>> SearchAsync(
        string query, int limit, CancellationToken ct)
    {
        query = query.Trim();
        if (query.Length < 2)
            throw new ArgumentException("FIDE search needs at least two characters.", nameof(query));

        await GetPlayersAsync(ct).ConfigureAwait(false);
        var index = _index ?? throw new InvalidOperationException("FIDE estate index was not published.");
        string canonical = PlayerAlias.Canonical(query);
        return await Task.Run(
            () => SearchPlayers(index, canonical, limit, ct),
            ct).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<FidePlayerCandidate>> TopAsync(
        string cohort, int? limit, CancellationToken ct, IReadOnlySet<string>? linked = null)
    {
        cohort = cohort.Trim().ToLowerInvariant();
        if (!ChessGameFetcher.FideCohorts.Contains(cohort))
            throw new ArgumentException($"unknown FIDE cohort '{cohort}'", nameof(cohort));

        await GetPlayersAsync(ct).ConfigureAwait(false);
        var index = _index ?? throw new InvalidOperationException("FIDE estate index was not published.");
        return await Task.Run(
            () => TopPlayers(index, cohort, limit, DateTime.UtcNow.Year, ct, linked),
            ct).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<FidePlayerCandidate>> TopByTitleAsync(
        string cohort, string? title, int limit, CancellationToken ct)
    {
        cohort = string.IsNullOrWhiteSpace(cohort) ? "open" : cohort.Trim().ToLowerInvariant();
        if (!ChessGameFetcher.FideCohorts.Contains(cohort))
            throw new ArgumentException($"unknown FIDE cohort '{cohort}'", nameof(cohort));
        string? normTitle = string.IsNullOrWhiteSpace(title) ? null : title.Trim().ToUpperInvariant();

        await GetPlayersAsync(ct).ConfigureAwait(false);
        var index = _index ?? throw new InvalidOperationException("FIDE estate index was not published.");
        return await Task.Run(
            () => TopPlayers(index, cohort, limit, DateTime.UtcNow.Year, ct, linked: null, title: normTitle),
            ct).ConfigureAwait(false);
    }

    public static async Task<FidePlayerCandidate> FindByIdAsync(
        string fideId, CancellationToken ct)
    {
        fideId = fideId.Trim();
        if (fideId.Length is < 4 or > 12 || !fideId.All(char.IsDigit))
            throw new ArgumentException("FIDE identifier must contain 4 to 12 digits.", nameof(fideId));

        await GetPlayersAsync(ct).ConfigureAwait(false);
        var index = _index ?? throw new InvalidOperationException("FIDE estate index was not published.");
        return index.TryFindById(fideId, out var player)
            ? ToCandidate(player)
            : throw new KeyNotFoundException($"FIDE id {fideId} is absent from the official rating list.");
    }

    internal static IReadOnlyList<FidePlayerCandidate> SearchXml(
        Stream xml, string query, int limit, CancellationToken ct = default, int? parseWorkers = null)
    {
        var players = ParsePlayers(xml, MaxXmlBytes, ct, parseWorkers);
        return SearchPlayers(
            new FideRatingIndex(players),
            PlayerAlias.Canonical(query.Trim()),
            limit,
            ct);
    }

    internal static IReadOnlyList<FidePlayerCandidate> TopXml(
        Stream xml, string cohort, int limit, int currentYear,
        CancellationToken ct = default, int? parseWorkers = null)
    {
        var players = ParsePlayers(xml, MaxXmlBytes, ct, parseWorkers);
        return TopPlayers(
            new FideRatingIndex(players),
            cohort.Trim().ToLowerInvariant(), limit, currentYear, ct);
    }

    internal static IReadOnlyList<FidePlayerCandidate> SearchArchive(
        byte[] archive, string query, int limit, CancellationToken ct = default, int? parseWorkers = null)
    {
        var players = ParseArchive(archive, ct, parseWorkers);
        return SearchPlayers(
            new FideRatingIndex(players),
            PlayerAlias.Canonical(query.Trim()),
            limit,
            ct);
    }

    internal static IReadOnlyList<FidePlayerCandidate> TopArchive(
        byte[] archive, string cohort, int limit, int currentYear,
        CancellationToken ct = default, int? parseWorkers = null)
    {
        var players = ParseArchive(archive, ct, parseWorkers);
        return TopPlayers(
            new FideRatingIndex(players),
            cohort.Trim().ToLowerInvariant(), limit, currentYear, ct);
    }

    internal static Player[] ProjectXml(
        Stream xml, int parseWorkers, CancellationToken ct = default)
        => ParsePlayers(xml, MaxXmlBytes, ct, parseWorkers);

    internal static string? LastRefreshError => _lastRefreshError;
    internal static DateTimeOffset CachedFetchedAt => _playersFetchedAt;

    private static IReadOnlyList<FidePlayerCandidate> SearchPlayers(
        FideRatingIndex index, string canonical, int cap, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cap);
        string compact = canonical.Replace(" ", "", StringComparison.Ordinal);
        string[] queryTokens = canonical.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var players = index.Players;
        var matches = new List<(Player Player, int Score)>(Math.Min(cap, 256));

        for (int i = 0; i < players.Length; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            var player = players[i];
            int score = CandidateScore(canonical, compact, queryTokens, player.Name);
            if (score < 10)
                matches.Add((player, score));
        }

        return matches
            .OrderBy(static x => x.Score)
            .ThenByDescending(static x => x.Player.Standard)
            .ThenBy(static x => x.Player.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static x => x.Player.FideId, StringComparer.Ordinal)
            .Take(cap)
            .Select(static x => ToCandidate(x.Player))
            .ToArray();
    }

    internal static IReadOnlyList<FidePlayerCandidate> TopPlayers(
        FideRatingIndex index, string cohort, int? limit, int currentYear, CancellationToken ct,
        IReadOnlySet<string>? linked = null, string? title = null)
    {
        if (limit is <= 0 || (limit == null && linked == null)) throw new ArgumentOutOfRangeException(nameof(limit));
        int rank = 0;
        string mode = Mode(cohort);
        bool women = cohort.StartsWith("women", StringComparison.Ordinal)
            || cohort.StartsWith("girls", StringComparison.Ordinal);
        bool junior = cohort.StartsWith("juniors", StringComparison.Ordinal)
            || cohort.StartsWith("girls", StringComparison.Ordinal);
        int juniorBirthFloor = currentYear - 20;
        int seen = 0;
        var result = new List<FidePlayerCandidate>();

        // The expensive rating sort is already materialized once in FideRatingIndex. Walk the
        // requested plane until enough eligible cohort members have been found.
        foreach (var player in index.Ranked(mode))
        {
            if ((++seen & 4095) == 0) ct.ThrowIfCancellationRequested();
            if (IsInactive(player.Flag)) continue;
            if (women && !player.Sex.Equals("F", StringComparison.OrdinalIgnoreCase)) continue;
            if (junior && player.BirthYear < juniorBirthFloor) continue;
            if (title != null && !player.Title.Equals(title, StringComparison.OrdinalIgnoreCase)) continue;

            rank++;
            if (linked != null && !linked.Contains(player.FideId)) continue;
            result.Add(ToCandidate(player) with { Rank = rank });
            if (result.Count == limit) break;
        }

        return result;
    }

    private static async Task<Player[]> GetPlayersAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var cached = Volatile.Read(ref _players);
        if (cached is not null)
        {
            if (now - _playersFetchedAt >= RefreshAfter)
                EnsureBackgroundRefresh();
            return cached;
        }

        await EstateGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            now = DateTimeOffset.UtcNow;
            cached = Volatile.Read(ref _players);
            if (cached is not null)
            {
                if (now - _playersFetchedAt >= RefreshAfter)
                    EnsureBackgroundRefresh();
                return cached;
            }

            FideRatingSnapshot.Loaded? snapshot = null;
            try
            {
                snapshot = await FideRatingSnapshot.TryLoadAsync(
                    FideRatingSnapshot.DefaultPath, ct).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                Laplace.Ops.LaplaceLogging.LogWarning(typeof(FideRatingList), ex, "FIDE snapshot read failed.");
                _lastRefreshError = $"FIDE snapshot read failed: {ex.Message}";
            }
            catch (UnauthorizedAccessException ex)
            {
                Laplace.Ops.LaplaceLogging.LogWarning(typeof(FideRatingList), ex, "FIDE snapshot read failed.");
                _lastRefreshError = $"FIDE snapshot read failed: {ex.Message}";
            }

            if (snapshot is not null)
            {
                PublishPlayers(snapshot.Players, snapshot.FetchedAt);
                if (now - snapshot.FetchedAt >= RefreshAfter)
                    EnsureBackgroundRefresh();
                return snapshot.Players;
            }

            return await RefreshUnderGateAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            EstateGate.Release();
        }
    }

    private static void EnsureBackgroundRefresh()
    {
        lock (RefreshSync)
        {
            if (_refreshTask is { IsCompleted: false })
                return;

            _refreshTask = Task.Run(async () =>
            {
                await EstateGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    await RefreshUnderGateAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException
                    or IOException
                    or UnauthorizedAccessException
                    or InvalidDataException
                    or TaskCanceledException)
                {
                    // Stale-while-refresh: the last valid publication remains live. The
                    // error is retained for diagnostics rather than poisoning readers.
                    _lastRefreshError = $"FIDE background refresh failed: {ex.Message}";
                    Laplace.Ops.LaplaceLogging.LogWarning(typeof(FideRatingList), ex, "FIDE background refresh failed; retaining the last valid publication.");
                }
                finally
                {
                    EstateGate.Release();
                }
            });
        }
    }

    private static async Task<Player[]> RefreshUnderGateAsync(CancellationToken ct)
    {
        DateTimeOffset fetchedAt = DateTimeOffset.UtcNow;
        // Stream the FIDE zip archive directly to disk while hashing so a 4 GiB hosting VM
        // never retains both the raw zip byte[] and the parsed player array simultaneously.
        (string archivePath, string archiveSha256) = await DownloadArchiveToTempFileAsync(ct).ConfigureAwait(false);
        Player[] players;
        try
        {
            players = await Task.Run(() => ParseArchiveFile(archivePath, ct), ct).ConfigureAwait(false);
        }
        finally
        {
            try { if (File.Exists(archivePath)) File.Delete(archivePath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        if (players.Length == 0)
            throw new InvalidDataException(
                "FIDE published rating artifact parsed successfully but contained no valid player records.");

        string? persistenceError = null;
        try
        {
            await FideRatingSnapshot.SaveAsync(
                FideRatingSnapshot.DefaultPath,
                players,
                fetchedAt,
                archiveSha256,
                ct).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            Laplace.Ops.LaplaceLogging.LogWarning(typeof(FideRatingList), ex, "FIDE snapshot persistence failed.");
            persistenceError = $"FIDE snapshot persist failed: {ex.Message}";
        }
        catch (UnauthorizedAccessException ex)
        {
            Laplace.Ops.LaplaceLogging.LogWarning(typeof(FideRatingList), ex, "FIDE snapshot persistence failed.");
            persistenceError = $"FIDE snapshot persist failed: {ex.Message}";
        }

        PublishPlayers(players, fetchedAt);
        _lastRefreshError = persistenceError;
        return players;
    }

    private static void PublishPlayers(Player[] players, DateTimeOffset fetchedAt)
    {
        // Build every immutable index before publishing the generation pointer. Readers that
        // observe _players are therefore guaranteed to observe an index for the same estate.
        var index = new FideRatingIndex(players);
        _index = index;
        _playersFetchedAt = fetchedAt;
        Volatile.Write(ref _players, index.Players);
    }

    private static async Task<(string Path, string Sha256)> DownloadArchiveToTempFileAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, XmlArchiveUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/zip"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream", 0.9));
        using var response = await Http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length > MaxArchiveBytes)
            throw new InvalidDataException(
                $"FIDE rating archive is larger than the {MaxArchiveBytes} byte safety cap.");

        string tempPath = Path.Combine(
            Path.GetTempPath(),
            $"laplace-fide-archive-{Environment.ProcessId}-{Guid.NewGuid():N}.zip");
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var file = new FileStream(
                tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var block = new byte[256 * 1024];
            long total = 0;
            int read;
            while ((read = await stream.ReadAsync(block.AsMemory(0, block.Length), ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > MaxArchiveBytes)
                    throw new InvalidDataException(
                        $"FIDE rating archive exceeded the {MaxArchiveBytes} byte safety cap while reading.");
                hash.AppendData(block, 0, read);
                await file.WriteAsync(block.AsMemory(0, read), ct).ConfigureAwait(false);
            }
            return (tempPath, Convert.ToHexString(hash.GetCurrentHash()));
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    private static Player[] ParseArchiveFile(
        string archivePath, CancellationToken ct, int? parseWorkers = null)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        return ParseZipArchive(zip, ct, parseWorkers);
    }

    private static Player[] ParseArchive(
        byte[] archive, CancellationToken ct, int? parseWorkers = null)
    {
        using var backing = new MemoryStream(archive, writable: false);
        using var zip = new ZipArchive(backing, ZipArchiveMode.Read, leaveOpen: false);
        return ParseZipArchive(zip, ct, parseWorkers);
    }

    private static Player[] ParseZipArchive(
        ZipArchive zip, CancellationToken ct, int? parseWorkers)
    {
        var xmlEntries = zip.Entries
            .Where(e => e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => e.Name.Contains("players", StringComparison.OrdinalIgnoreCase))
            .ThenBy(e => e.FullName, StringComparer.Ordinal)
            .ToArray();
        if (xmlEntries.Length == 0)
            throw new InvalidDataException("FIDE rating archive did not contain an XML player list.");

        var entry = xmlEntries[0];
        if (entry.Length <= 0 || entry.Length > MaxXmlBytes)
            throw new InvalidDataException("FIDE XML player list has an invalid expanded size.");

        using var input = entry.Open();
        return ParsePlayers(input, entry.Length, ct, parseWorkers);
    }

    /// <summary>
    /// The source framer recognizes only the provider's repeated record boundary;
    /// native projection owns the fields. Independent grammar batches are projected on
    /// topology-sized CPU workers, while the number of live batch buffers remains bounded.
    /// Source order is restored by batch ordinal before domain normalization.
    /// </summary>
    private static Player[] ParsePlayers(
        Stream xml, long maximumBytes, CancellationToken ct, int? parseWorkers = null)
    {
        int defaultWorkers = CpuTopology.ResolveCpuBoundWorkers();
        // On small hosting VMs (< 8 GiB RAM), bound concurrent native XML grammar batch
        // workers to 2 so peak batch buffer memory stays well inside host RAM.
        if (parseWorkers is null && GC.GetGCMemoryInfo().TotalAvailableMemoryBytes < 8L * 1024 * 1024 * 1024)
            defaultWorkers = Math.Min(defaultWorkers, 2);
        int workerCount = Math.Clamp(parseWorkers ?? defaultWorkers, 1, MaxProjectionWorkers);

        using var pipelineCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        CancellationToken token = pipelineCts.Token;
        var projectedBatches = new Dictionary<int, Player[]>();
        var inFlight = new List<(int Ordinal, Task<Player[]> Work)>(workerCount);
        using var batch = new MemoryStream(MaxGrammarBatchBytes);
        var block = new byte[256 * 1024];
        byte[] carry = [];
        long total = 0;
        int batchCount = 0;
        int batchOrdinal = 0;

        void DrainOne()
        {
            token.ThrowIfCancellationRequested();
            Task<Player[]> completed = Task.WhenAny(inFlight.Select(static x => x.Work))
                .WaitAsync(token).GetAwaiter().GetResult();
            int index = inFlight.FindIndex(x => ReferenceEquals(x.Work, completed));
            if (index < 0) throw new InvalidOperationException("FIDE projection worker result was lost.");
            var item = inFlight[index];
            projectedBatches[item.Ordinal] = item.Work.GetAwaiter().GetResult();
            inFlight.RemoveAt(index);
        }

        void FlushBatch()
        {
            if (batchCount == 0) return;
            byte[] payload = batch.ToArray();
            int ordinal = batchOrdinal++;
            inFlight.Add((ordinal, Task.Run(
                () => ParsePlayerProjectionBatch(payload, token), token)));
            batch.SetLength(0);
            batchCount = 0;
            if (inFlight.Count >= workerCount) DrainOne();
        }

        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read = xml.Read(block, 0, block.Length);
                if (read == 0) break;
                total += read;
                if (total > maximumBytes)
                    throw new InvalidDataException(
                        $"FIDE XML player list exceeded the {maximumBytes} byte safety cap while reading.");

                var window = new byte[checked(carry.Length + read)];
                carry.CopyTo(window, 0);
                block.AsSpan(0, read).CopyTo(window.AsSpan(carry.Length));

                int scan = 0;
                int keepFrom = Math.Max(0, window.Length - PlayerOpenTag.Length + 1);
                while (scan < window.Length)
                {
                    int relativeStart = window.AsSpan(scan).IndexOf(PlayerOpenTag);
                    if (relativeStart < 0) break;
                    int recordStart = scan + relativeStart;
                    int closeSearchStart = checked(recordStart + PlayerOpenTag.Length);
                    int relativeClose = window.AsSpan(closeSearchStart).IndexOf(PlayerCloseTag);
                    if (relativeClose < 0)
                    {
                        keepFrom = recordStart;
                        break;
                    }

                    int recordEnd = checked(closeSearchStart + relativeClose + PlayerCloseTag.Length);
                    int recordLength = recordEnd - recordStart;
                    if (recordLength > MaxGrammarBatchBytes)
                        throw new InvalidDataException("FIDE XML player record exceeds the grammar batch cap.");

                    if (batchCount > 0
                        && (batchCount >= MaxPlayersPerGrammarBatch
                            || batch.Length + recordLength > MaxGrammarBatchBytes))
                        FlushBatch();

                    batch.Write(window, recordStart, recordLength);
                    batchCount++;
                    scan = recordEnd;
                    keepFrom = Math.Max(scan, window.Length - PlayerOpenTag.Length + 1);
                }

                int carryLength = window.Length - keepFrom;
                if (carryLength > MaxGrammarBatchBytes)
                    throw new InvalidDataException("FIDE XML player record is missing its closing tag.");
                carry = carryLength == 0 ? [] : window.AsSpan(keepFrom).ToArray();
            }

            if (carry.AsSpan().IndexOf(PlayerOpenTag) >= 0)
                throw new InvalidDataException("FIDE XML player record is missing its closing tag.");

            FlushBatch();
            while (inFlight.Count > 0) DrainOne();
        }
        catch
        {
            pipelineCts.Cancel();
            DrainFailedWorkers(inFlight.Select(static x => (Task)x.Work));
            throw;
        }

        int totalValid = 0;
        for (int ordinal = 0; ordinal < batchOrdinal; ordinal++)
        {
            if (!projectedBatches.TryGetValue(ordinal, out var projected))
                throw new InvalidDataException($"FIDE projection omitted batch {ordinal}.");
            totalValid += projected.Length;
        }

        if (totalValid == 0)
            throw new InvalidDataException(
                "FIDE XML player list did not contain canonical <player> records.");

        var result = new Player[totalValid];
        int offset = 0;
        for (int ordinal = 0; ordinal < batchOrdinal; ordinal++)
        {
            var projected = projectedBatches[ordinal];
            projectedBatches.Remove(ordinal);
            Array.Copy(projected, 0, result, offset, projected.Length);
            offset += projected.Length;
        }
        return InternSharedFields(result);
    }

    internal static void DrainFailedWorkers(IEnumerable<Task> workers)
    {
        try { Task.WhenAll(workers).Wait(); }
        catch (Exception failure)
        {
            var causes = (failure is AggregateException aggregate
                    ? aggregate.Flatten().InnerExceptions : new[] { failure }.AsEnumerable())
                .Where(error => error is not OperationCanceledException)
                .Distinct<Exception>(ReferenceEqualityComparer.Instance).ToArray();
            if (causes.Length == 0) return;
            var retained = new AggregateException("FIDE projection workers failed during failure cleanup.", causes);
            Laplace.Ops.LaplaceLogging.ReportProcessFailure("FIDE_WORKER_DRAIN_FAILED", retained);
        }
    }

    private static Player[] ParsePlayerProjectionBatch(
        byte[] records, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var projected = new FidePlayerProjection[MaxPlayersPerGrammarBatch];
        int count = FideXmlProjection.Project(records, projected);
        var players = new List<Player>(count);
        for (int i = 0; i < count; i++)
        {
            if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
            ref readonly FidePlayerProjection p = ref projected[i];
            string fideId = Text(records, p.FideId);
            if (fideId.Length is < 4 or > 12 || !fideId.All(char.IsDigit))
                continue;
            string name = Text(records, p.Name);
            if (string.IsNullOrWhiteSpace(name))
                continue;
            players.Add(new Player(
                fideId,
                name,
                Text(records, p.Country).ToUpperInvariant(),
                Text(records, p.Sex).ToUpperInvariant(),
                NormalizeTitle(Text(records, p.Title)),
                Int(Text(records, p.StandardRating)),
                Int(Text(records, p.RapidRating)),
                Int(Text(records, p.BlitzRating)),
                BirthYear(Text(records, p.Birthday)),
                Text(records, p.Flag)));
        }
        return players.ToArray();
    }

    private static string Text(ReadOnlySpan<byte> utf8, NativeTextSpan span)
    {
        int offset = checked((int)span.Offset);
        int length = checked((int)span.Length);
        if (offset < 0 || length < 0 || offset > utf8.Length - length)
            throw new InvalidDataException("native FIDE XML projection returned an invalid byte span");
        return WebUtility.HtmlDecode(Encoding.UTF8.GetString(utf8.Slice(offset, length))).Trim();
    }

    private static FidePlayerCandidate ToCandidate(Player p)
        => new(p.FideId, p.Name, p.Title, p.Federation,
            p.Standard, p.Rapid, p.Blitz, p.BirthYear, null);

    private static int CandidateScore(
        string canonicalQuery,
        string compactQuery,
        string[] queryTokens,
        string rawName)
    {
        string canonicalName = PlayerAlias.Canonical(rawName);
        if (canonicalQuery == canonicalName) return 0;
        if (CompactEquals(canonicalName, compactQuery)) return 1;
        if (queryTokens.Length > 0 && ContainsAllSpaceTokens(canonicalName, queryTokens)) return 2;
        if (canonicalName.Contains(canonicalQuery, StringComparison.Ordinal)) return 3;
        return 10;
    }

    private static bool CompactEquals(string canonicalName, string compactQuery)
    {
        int q = 0;
        for (int i = 0; i < canonicalName.Length; i++)
        {
            char c = canonicalName[i];
            if (c == ' ') continue;
            if (q >= compactQuery.Length || c != compactQuery[q]) return false;
            q++;
        }
        return q == compactQuery.Length;
    }

    private static bool ContainsAllSpaceTokens(string canonicalName, string[] queryTokens)
    {
        ReadOnlySpan<char> span = canonicalName;
        foreach (string token in queryTokens)
        {
            bool found = false;
            int pos = 0;
            while (pos < span.Length)
            {
                while (pos < span.Length && span[pos] == ' ') pos++;
                int start = pos;
                while (pos < span.Length && span[pos] != ' ') pos++;
                if (pos > start && span[start..pos].SequenceEqual(token))
                {
                    found = true;
                    break;
                }
            }
            if (!found) return false;
        }
        return true;
    }

    private static string Mode(string cohort)
        => cohort.EndsWith("_rapid", StringComparison.Ordinal) ? "rapid"
            : cohort.EndsWith("_blitz", StringComparison.Ordinal) ? "blitz"
            : "standard";

    private static bool IsInactive(string flag)
        => flag.Contains('I') || flag.Contains('i');

    private static int Int(string value)
        => int.TryParse(value, out int parsed) ? parsed : 0;

    private static int BirthYear(string value)
    {
        var digits = new string(value.TakeWhile(char.IsDigit).ToArray());
        return digits.Length >= 4 && int.TryParse(digits[..4], out int year) ? year : 0;
    }

    private static string NormalizeTitle(string value)
        => value.Trim().ToUpperInvariant() switch
        {
            "G" => "GM",
            "M" => "IM",
            "F" => "FM",
            "C" => "CM",
            "WG" => "WGM",
            "WM" => "WIM",
            "WF" => "WFM",
            "WC" => "WCM",
            var title => title,
        };

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Laplace-Chess-Ingest/1.0");
        return client;
    }
}
