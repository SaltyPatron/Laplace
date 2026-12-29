using System.Text.Json;
using Laplace.Engine.Core;
using Npgsql;
using Xunit;

namespace Laplace.Data.Tests;

[Trait("Category", "RequiresNetwork")]
[Trait("Tier", "live")]
public sealed class LiveSubstrateQueriesTests
{
    private static async Task<NpgsqlDataSource?> TryOpenLiveDataSourceAsync()
    {
        List<string> candidates = [];
        var explicitConn = Environment.GetEnvironmentVariable("LAPLACE_TEST_CONNINFO");
        if (!string.IsNullOrWhiteSpace(explicitConn))
            candidates.Add(explicitConn);
        try
        {
            var configured = LaplaceInstall.PostgresConnectionString();
            if (!string.IsNullOrWhiteSpace(configured))
                candidates.Add(configured);
        }
        catch (InvalidOperationException)
        {
        }
        candidates.Add("Host=127.0.0.1;Port=5432;Username=ahart;Database=laplace;Timeout=3;Command Timeout=15");

        foreach (var connString in candidates.Distinct(StringComparer.Ordinal))
        {
            NpgsqlDataSource? ds = null;
            try
            {
                ds = NpgsqlDataSource.Create(connString);
                await using var conn = await ds.OpenConnectionAsync();
                await using var cmd = new NpgsqlCommand("SELECT 1 FROM public.consensus LIMIT 1", conn);
                _ = await cmd.ExecuteScalarAsync();
                return ds;
            }
            catch
            {
                if (ds is not null)
                    await ds.DisposeAsync();
            }
        }
        return null;
    }

    private static async Task<byte[]> ResolveTextIdAsync(NpgsqlConnection conn, string text)
    {
        await using var cmd = new NpgsqlCommand("SELECT public.blake3_send(public.laplace_text_id($1))", conn);
        cmd.Parameters.AddWithValue(text);
        return (byte[])(await cmd.ExecuteScalarAsync())!;
    }

    [SkippableFact]
    public async Task PeerPrefixesFollowTheRequestedLimitAndExploreUsesTheFilteredProjection()
    {
        await using var ds = await TryOpenLiveDataSourceAsync();
        Skip.If(ds is null, "Live laplace PostgreSQL database not reachable.");
        await using var conn = await ds!.OpenConnectionAsync();
        var id = await ResolveTextIdAsync(conn, "Paris");
        var word = Hash128.FromBytes(id);
        var small = await NpgsqlSubstrateReads.ResolveSemanticPeersAsync(ds, [word], limitPerWord: 1);
        var large = await NpgsqlSubstrateReads.ResolveSemanticPeersAsync(ds, [word, word], limitPerWord: 8);
        var empty = await NpgsqlSubstrateReads.ResolveSemanticPeersAsync(ds, [word], limitPerWord: 0);
        Assert.Single(small![word]);
        Assert.Equal(8, large![word].Distinct().Count());
        Assert.Equal(large[word][0], small[word][0]);
        Assert.Empty(empty!);

        var raw = await NpgsqlSubstrateReads.SalientFactsAsync(conn, id, 12, default);
        var semantic = await NpgsqlSubstrateReads.SalientFactsAsync(conn, id, 12, default, filterMeta: true);
        Assert.NotEmpty(semantic);
        Assert.False(raw.SequenceEqual(semantic));
        await using var cmd = new NpgsqlCommand("""
            SELECT relation_label, object_label, confidence::numeric, witnesses
            FROM public.laplace_entity_claims(ARRAY[$1::bytea], 1::smallint, 12, true, false, 160)
            """, conn);
        cmd.Parameters.AddWithValue(id);
        await using var reader = await cmd.ExecuteReaderAsync();
        var expected = new List<NpgsqlSubstrateReads.SalientFactRow>();
        while (await reader.ReadAsync())
            expected.Add(new(reader.GetString(0), reader.GetString(1), reader.GetDecimal(2), reader.GetInt64(3)));
        Assert.Equal(expected, semantic);
    }

    [SkippableFact]
    public async Task CoreReadMethods_ExecuteWithoutSqlErrorsOnLiveDatabase()
    {
        await using var ds = await TryOpenLiveDataSourceAsync();
        Skip.If(ds is null, "Live laplace PostgreSQL database not reachable.");

        await using var conn = await ds!.OpenConnectionAsync();
        var witnesses = await NpgsqlSubstrateReads.SourceCountsApproxAsync(conn, CancellationToken.None, timeoutSeconds: 10);
        Assert.NotEmpty(witnesses);

        using var explorer = new LaplaceEngineRuntime(LaplaceEngineRuntime.FormatLibpqConnInfo(ds.ConnectionString));
        var relations = explorer.BandLeaders([1, 2, 3, 4], 10, null, null, CancellationToken.None);
        Assert.Equal(new[] { 1, 2, 3, 4 }, relations.Select(r => r.Band).Distinct().ToArray());

        var dogId = await ResolveTextIdAsync(conn, "dog");
        var record = await NpgsqlSubstrateReads.EntityRecordAsync(ds, dogId, CancellationToken.None);
        Assert.True(record.Confirmed + record.Contested + record.Refuted + record.Thin >= 0);

        var web = await NpgsqlSubstrateReads.ExploreWebAsync(
            conn, dogId, hops: 2, fanout: 12, maxNodes: 64, timeoutSeconds: 10, CancellationToken.None);
        Assert.NotEmpty(web);
        Assert.All(web, edge =>
        {
            Assert.True(edge.CompleteWeight > 0.5, $"Positive claim weight should use mu (got {edge.CompleteWeight})");
            Assert.False(edge.Refuted);
        });
        var induced = await NpgsqlSubstrateReads.ExploreInducedEdgesAsync(
            conn, [dogId, await ResolveTextIdAsync(conn, "fake")], timeoutSeconds: 10, CancellationToken.None);
        Assert.All(induced, edge =>
        {
            if (edge.Rating >= 1500m) Assert.False(edge.Refuted);
            if (edge.Rating >= 1500m) Assert.True(edge.CompleteWeight > 0.5);
            Assert.NotEqual(edge.TypeIdHex, edge.ObjectIdHex);
        });

        var taxonomy = await NpgsqlSubstrateReads.TaxonomyTreeAsync(
            ds, dogId, depth: 3, childLimit: 10, CancellationToken.None);
        Assert.Contains(taxonomy, t => t.Dir == "self");
        Assert.Contains(taxonomy, t => t.Dir == "up");
        Assert.Contains(taxonomy, t => t.Dir == "down");
        Assert.Contains(taxonomy, t => t.Dir == "up" && t.Label.Contains("canid", StringComparison.OrdinalIgnoreCase));

        var translations = await NpgsqlSubstrateReads.TranslationsAsync(
            ds, "dog", limit: 10, CancellationToken.None);
        Assert.NotNull(translations);
        Assert.All(translations, t =>
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Translation));
            Assert.False(string.IsNullOrWhiteSpace(t.Language));
        });

        var completions = await NpgsqlSubstrateReads.CompletionsAsync(
            conn, "dog", limit: 5, CancellationToken.None);
        Assert.NotNull(completions);

        var catId = await ResolveTextIdAsync(conn, "cat");

        var sourceStatus = await NpgsqlSubstrateReads.SourceStatusAsync(
            ds, source: null, CancellationToken.None);
        Assert.NotEmpty(sourceStatus);

        _ = await NpgsqlSubstrateReads.EvidenceCountAsync(conn, dogId, CancellationToken.None);
        _ = await NpgsqlSubstrateReads.EvidenceSeriesReceiptAsync(conn, dogId, limit: 10, inbound: false, CancellationToken.None);
        _ = await NpgsqlSubstrateReads.EvidenceSeriesReceiptAsync(conn, dogId, limit: 10, inbound: true, CancellationToken.None);
        _ = await NpgsqlSubstrateReads.EvidenceCountsBatchAsync(conn, [dogId, catId], CancellationToken.None);
        _ = await NpgsqlSubstrateReads.AttestationsOutBatchAsync(conn, [dogId, catId], perId: 5, CancellationToken.None);
        _ = await NpgsqlSubstrateReads.EvidenceForTargetAsync(conn, "dog", limit: 10, CancellationToken.None);
        _ = await NpgsqlSubstrateReads.RelationSummaryAsync(ds, dogId, catId, CancellationToken.None);
        _ = await NpgsqlSubstrateReads.ContrastAsync(ds, dogId, catId, limit: 10, CancellationToken.None);
        _ = await NpgsqlSubstrateReads.SalientFactsAsync(ds, dogId, limit: 6, CancellationToken.None);
        var ingestedSource = sourceStatus.FirstOrDefault(s => s.Ingested, sourceStatus[0]);
        _ = await NpgsqlSubstrateReads.SourceRosterAsync(ds, ingestedSource.SourceId, limit: 5, CancellationToken.None);

        var salient = await NpgsqlSubstrateReads.ResolveSalientWordAsync(
            ds, ["what", "is", "photosynthesis"], CancellationToken.None);
        Assert.NotNull(salient);
        Assert.Equal("photosynthesis", salient!.Label);

        var photoIntent = await NpgsqlSubstrateReads.RecallIntentAsync(
            ds, "define", salient.Id, null, null, null, null, CancellationToken.None);
        Assert.Contains(photoIntent, r => r.Reply.Contains("synthesis of compounds", StringComparison.OrdinalIgnoreCase));

        // Verify RelationBandsAsync returns real bands 1..5 with real GIN holder counts (not hardcoded 233).
        var bands = await NpgsqlSubstrateReads.RelationBandsAsync(ds, CancellationToken.None);
        Assert.Equal(5, bands.Count);
        Assert.All(bands, b => Assert.NotEqual(233L, b.RelationTypes));
        Assert.Contains(bands, b => b.Band == 1 && b.ConsensusRows > 0);
        Assert.Contains(bands, b => b.Band == 2 && b.ConsensusRows > 0);
        Assert.Contains(bands, b => b.Band == 3 && b.ConsensusRows > 0);

        // Verify RecallIntentAsync dispatches distinct real operators per shape and fails loud on invalid shapes/args.
        var whatIsDog = await NpgsqlSubstrateReads.RecallIntentAsync(
            ds, "what_is", dogId, null, null, null, null, CancellationToken.None);
        Assert.NotEmpty(whatIsDog);
        Assert.Contains(whatIsDog, r =>
            r.Reply.Contains("canid", StringComparison.OrdinalIgnoreCase)
            || r.Reply.Contains("canine", StringComparison.OrdinalIgnoreCase));

        var relatedDog = await NpgsqlSubstrateReads.RecallIntentAsync(
            ds, "related", dogId, null, "lexical sense", null, null, CancellationToken.None);
        Assert.NotEmpty(relatedDog);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            NpgsqlSubstrateReads.RecallIntentAsync(ds, "related", dogId, null, null, null, null, CancellationToken.None));

        var canineId = await ResolveTextIdAsync(conn, "canine");
        var isADogCanine = await NpgsqlSubstrateReads.RecallIntentAsync(
            ds, "is_a", dogId, canineId, null, null, null, CancellationToken.None);
        Assert.NotEmpty(isADogCanine);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            NpgsqlSubstrateReads.RecallIntentAsync(ds, "is_a", dogId, null, null, null, null, CancellationToken.None));

        var reasonDogCat = await NpgsqlSubstrateReads.RecallIntentAsync(
            ds, "reason", dogId, catId, null, null, null, CancellationToken.None);
        Assert.Contains(reasonDogCat, r => r.Reply.Contains(" -> ", StringComparison.Ordinal));

        var walkDog = await NpgsqlSubstrateReads.RecallIntentAsync(
            ds, "walk", dogId, null, null, null, null, CancellationToken.None);
        Assert.Contains(walkDog, r => r.Reply.Contains(" -> ", StringComparison.Ordinal));

        _ = await NpgsqlSubstrateReads.RecallIntentAsync(
            ds, "complete", dogId, null, null, null, null, CancellationToken.None);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            NpgsqlSubstrateReads.RecallIntentAsync(ds, "nonexistent_shape", dogId, null, null, null, null, CancellationToken.None));

        // Verify BandFactsAsync filters distinctly by band and fails loud on invalid band IDs.
        var band1Facts = await NpgsqlSubstrateReads.BandFactsAsync(ds, dogId, bands: [1], limit: 10, CancellationToken.None);
        var band2Facts = await NpgsqlSubstrateReads.BandFactsAsync(ds, dogId, bands: [2], limit: 10, CancellationToken.None);
        Assert.NotEmpty(band1Facts);
        Assert.NotEmpty(band2Facts);
        Assert.NotEqual(
            band1Facts.Select(x => x.Reply).OrderBy(x => x, StringComparer.Ordinal),
            band2Facts.Select(x => x.Reply).OrderBy(x => x, StringComparer.Ordinal));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            NpgsqlSubstrateReads.BandFactsAsync(ds, dogId, bands: [999], limit: 10, CancellationToken.None));

        _ = await NpgsqlSubstrateReads.RecallSessionAsync(conn, "photosynthesis", null, CancellationToken.None);

        var hotTrace = await NpgsqlSubstrateReads.ForwardTraceStepsAsync(
            ds, "The opposite of hot is", steps: 24, maxStride: 5, spread: 0.0, topK: 10, hops: 2, fanout: 10, CancellationToken.None);
        Assert.NotEmpty(hotTrace);
        Assert.Contains(hotTrace, r => r.Event == "route" && r.OrderedContextCount > 0);
        Assert.Contains(hotTrace, r => r.Event == "emit" && r.OrderedContextCount > 0);

        explorer.ReadSnapshot(view =>
        {
            var branches = view.WalkBranches("photosynthesis", null, null, depth: 2, breadth: 8, limit: 100);
            Assert.All(branches, b => Assert.InRange(b.Depth, 1, 2));
            var fromId = view.WalkBranches(null, Hash128.FromBytes(dogId).ToHex(), null, 2, 3, 3);
            Assert.InRange(fromId.Length, 1, 3);
            Assert.All(fromId, b => Assert.StartsWith("dog -> ", b.Path));
            return branches.Length;
        }, CancellationToken.None);
        _ = await NpgsqlSubstrateReads.WalkBranchesBeamAsync(ds, dogId, relationType: null, bands: [2], depth: 2, breadth: 8, limit: 10, CancellationToken.None);
    }

    [SkippableFact]
    public async Task NameKeysPreserveTheWholeTrajectoryAndDistinctUnicodeReadings()
    {
        await using var ds = await TryOpenLiveDataSourceAsync();
        Skip.If(ds is null, "Live laplace PostgreSQL database not reachable.");
        await using var conn = await ds!.OpenConnectionAsync();
        using var engine = new LaplaceEngineRuntime(LaplaceEngineRuntime.FormatLibpqConnInfo(ds.ConnectionString));
        async Task<Hash128> Resolve(string input) => Hash128.FromBytes(await ResolveTextIdAsync(conn, input));
        string[] inputs = ["a", "dog", "a dog", "a  dog", " a dog ", "What is a dog?",
            "A dog. A cat.", "犬", "École", "Straße", "東京", "𐐀", "e\u0301", "é"];
        foreach (var input in inputs)
        {
            var exact = await Resolve(input);
            var direct = engine.ResolveNameKeys(input, false);
            var expanded = engine.ResolveNameKeys(input, true);
            Assert.Equal(exact, direct.Root);
            Assert.Equal(exact, expanded.Root);
            Assert.Empty(direct.Variants);
            Assert.DoesNotContain(exact, expanded.Variants);
            Assert.Equal(expanded.Variants.Length, expanded.Variants.Distinct().Count());
            var byId = engine.ResolveNameKeys(exact.ToHex(), true);
            Assert.Equal(exact, byId.Root);
            Assert.Empty(byId.Members);
            Assert.Empty(byId.Variants);
        }
        var phrase = engine.ResolveNameKeys("a dog", false);
        Assert.Contains(await Resolve("a"), phrase.Members);
        Assert.Contains(await Resolve("dog"), phrase.Members);
        Assert.DoesNotContain(await Resolve(" "), phrase.Members);
        Assert.NotEqual(phrase.Root, engine.ResolveNameKeys("a  dog", false).Root);
        Assert.Contains(await Resolve("STRASSE"), engine.ResolveNameKeys("Straße", true).Variants);
        Assert.Contains(await Resolve("école"), engine.ResolveNameKeys("École", true).Variants);
    }

    [SkippableFact]
    public async Task NamedEntitiesAsync_DiscoversCaseVariantsForKing()
    {
        await using var ds = await TryOpenLiveDataSourceAsync();
        Skip.If(ds is null, "Live laplace PostgreSQL database not reachable.");

        await using var conn = await ds!.OpenConnectionAsync();
        var kingLower = await ResolveTextIdAsync(conn, "king");
        var kingTitle = await ResolveTextIdAsync(conn, "King");
        var kingUpper = await ResolveTextIdAsync(conn, "KING");

        using var engine = new LaplaceEngineRuntime(LaplaceEngineRuntime.FormatLibpqConnInfo(ds.ConnectionString));
        var lower = Hash128.FromBytes(kingLower);
        var title = Hash128.FromBytes(kingTitle);
        var upper = Hash128.FromBytes(kingUpper);
        var query = new NameQuery(lower, [title, upper], [lower, title, upper], true, 25, 0, 2048);
        var hits = engine.Names(query, CancellationToken.None).Hits;
        Assert.Contains(hits, h => h.Id == lower && h.Matched == lower && h.MatchKind == "exact" &&
            h.Tier == 1 && h.Text == "king" && h.EntityMask.HasValue && h.PathMask.HasValue);
        Assert.Contains(hits, h => h.Id == title && h.Matched == title && h.Text == "King" &&
            h.MatchKind == "case_variant");

        Assert.NotEmpty(hits);
        Assert.Contains(hits, h => h.MatchKind is "exact" or "case_variant" or "member");
    }

    [SkippableFact]
    public async Task LeaderboardAsync_UsesConsensusStandingIndexAndStaysUnder50ms()
    {
        await using var ds = await TryOpenLiveDataSourceAsync();
        Skip.If(ds is null, "Live laplace PostgreSQL database not reachable.");

        await using var conn = await ds!.OpenConnectionAsync();
        using var engine = new LaplaceEngineRuntime(LaplaceEngineRuntime.FormatLibpqConnInfo(ds.ConnectionString));
        foreach (bool byMatches in new[] { false, true })
        {
            var page = engine.ReadSnapshot(view =>
            {
                var full = view.Leaderboard(0, 25, byMatches, null, null);
                Assert.Equal(25, full.Length);
                Assert.Equal(full[12..], view.Leaderboard(12, 13, byMatches, null, null));
                return full;
            }, CancellationToken.None);
            var ordered = byMatches ? page.OrderByDescending(r => r.Matches).ThenByDescending(r => r.Confidence)
                : page.OrderByDescending(r => r.Confidence).ThenByDescending(r => r.Matches);
            Assert.Equal(ordered.ThenBy(r => r.IdHex, StringComparer.Ordinal), page);
        }

        await using var explainCmd = new NpgsqlCommand(
            """
            EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)
            SELECT c.claim,
                   public.laplace_confidence(c.rating, c.deviation, 2::double precision) AS confidence,
                   c.rating,
                   c.deviation,
                   c.matches
            FROM public.consensus c
            WHERE c.matches > 0
            ORDER BY public.laplace_confidence(c.rating, c.deviation, 2::double precision) DESC, c.matches DESC, c.claim
            LIMIT 25
            """,
            conn);
        var planJson = (string)(await explainCmd.ExecuteScalarAsync())!;
        using var doc = JsonDocument.Parse(planJson);
        var root = doc.RootElement[0];
        double executionMs = root.GetProperty("Execution Time").GetDouble();
        Assert.Contains("laplace_confidence_matches_claim_idx", planJson, StringComparison.OrdinalIgnoreCase);
        Assert.True(executionMs < 50.0, $"Expected laplace_confidence_matches_claim_idx index scan < 50 ms, measured {executionMs:F2} ms.");
    }

    [SkippableFact]
    public async Task InstalledOps_RunCleanlyViaInvoker()
    {
        await using var ds = await TryOpenLiveDataSourceAsync();
        Skip.If(ds is null, "Live laplace PostgreSQL database not reachable.");

        foreach (var opName in new[] { "ops.source_status", "ops.activity", "ops.index_health" })
        {
            var res = await InstalledOpInvoker.InvokeAsync(ds!, opName, args: null, maxRows: 25, ct: CancellationToken.None);
            Assert.True(res.Error is null, $"{opName} returned error: {res.Error}");
        }
    }

    [SkippableFact]
    public async Task IngestJournal_RejectsDirectSubstrateInvocation()
    {
        await using var ds = await TryOpenLiveDataSourceAsync();
        Skip.If(ds is null, "Live laplace PostgreSQL database not reachable.");

        // Positive readback runs against the application journal in
        // IngestJournalServiceTests.LiveJournal_PreservesEveryRunAndTheLargestFileListing.
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            InstalledOpInvoker.InvokeAsync(ds!, "ops.ingest_runs", args: null, maxRows: 25, ct: CancellationToken.None));
        Assert.Equal(PostgresErrorCodes.FeatureNotSupported, error.SqlState);
        Assert.Contains("application database", error.MessageText, StringComparison.OrdinalIgnoreCase);
    }
}
