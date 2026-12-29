using System.Data;
using System.Diagnostics;
using Laplace.Data;
using Laplace.Data.Writer;
using Laplace.Engine.Core;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

namespace Laplace.Endpoints.OpenAICompat.Tests;

[Trait("Tier", "live"), Trait("Category", "RequiresNetwork")]
public sealed class LiveRecordReaderTests(ITestOutputHelper output)
{
    [SkippableFact]
    public async Task EntityDetailRetainsTheWitnessedSurfaceAndOrderedTrajectory()
    {
        var connection = Environment.GetEnvironmentVariable("LAPLACE_TEST_CONNINFO");
        Skip.If(string.IsNullOrWhiteSpace(connection), "Requires the populated substrate.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        await using var client = new SubstrateClient(connection);
        var id = Hash128.Text("dog").ToHex();
        var entity = await client.ExploreEntityAsync(id, 80, 40, timeout.Token);
        Assert.NotNull(entity);
        Assert.True(entity.Exists);
        Assert.Equal(id, entity.IdHex);
        Assert.NotEmpty(entity.Senses);
        Assert.Matches("^[a-f0-9]{64}$", entity.PathMask);
        Assert.Equal(new[] { "d", "o", "g" }.Select(s => Hash128.Text(s).ToHex()),
            entity.Constituents.Select(c => c.ChildIdHex));
    }

    [SkippableFact]
    public async Task EntitySnapshotPreservesGraphAndPreviewAndReleasesOnFailure()
    {
        var connection = Environment.GetEnvironmentVariable("LAPLACE_TEST_CONNINFO");
        Skip.If(string.IsNullOrWhiteSpace(connection), "Requires the populated substrate.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var ct = timeout.Token;
        using var runtime = new EngineRuntimeService(connection: LaplaceEngineRuntime.FormatLibpqConnInfo(connection));
        await using var client = new SubstrateClient(connection, runtime);
        var id = Hash128.Text("dog");
        var hex = id.ToHex();
        var expired = client.ReadSnapshot(v => v, ct);
        Assert.Throws<InvalidOperationException>(() => expired.Senses(id));
        var probeError = new InvalidDataException("consumer rejected page");
        Assert.Same(probeError, Assert.Throws<InvalidDataException>(() =>
            client.ReadSnapshot<int>(_ => throw probeError, ct)));
        var preview = await client.ExploreEntityPreviewAsync(hex, ct);
        var graph = await client.ExploreConsensusGraphAsync(hex, 1, 8, 16, ct);
        var detail = await client.ExploreEntityAsync(hex, 8, 8, ct);
        Assert.NotNull(preview);
        Assert.NotNull(detail);
        Assert.NotNull(graph);
        Assert.True(preview.Exists);
        Assert.Equal(detail.PathMask, preview.PathMask);
        Assert.Equal(detail.EvidenceCount, preview.EvidenceCount);
        Assert.Equal(detail.Label, preview.Label);
        Assert.NotEmpty(preview.PreviewFacts);
        Assert.NotEmpty(graph.Edges);
        Assert.Equal(hex, graph.IdHex);
        var absent = await client.ExploreEntityPreviewAsync(Hash128.Text("no-such-reading-98024d5941").ToHex(), ct);
        Assert.NotNull(absent);
        Assert.False(absent.Exists);
        Assert.Empty(absent.PreviewFacts);
    }

    [SkippableFact]
    public async Task ArenaChallengeRetainsWitnessedTargetAndAttribution()
    {
        var connection = Environment.GetEnvironmentVariable("LAPLACE_TEST_CONNINFO");
        Skip.If(string.IsNullOrWhiteSpace(connection), "Requires the populated substrate.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var ct = timeout.Token;
        using var runtime = new EngineRuntimeService(connection: LaplaceEngineRuntime.FormatLibpqConnInfo(connection));
        await using var client = new SubstrateClient(connection, runtime);
        var arena = new ArenaService(client, new ExploreDecomposeService(), new EngineConversationTurns(runtime));
        var challenge = await arena.GetChallengeAsync("highway_race", "desktop-qualification", ct);
        Assert.NotNull(challenge.Target);
        Assert.NotNull(challenge.Start);
        Assert.NotEmpty(challenge.Start.Neighbors);
        Assert.NotEqual(challenge.Start.Id, challenge.Target.Id);
        var wrong = await arena.VerifyChallengeAsync(challenge.Mode, challenge.Seed, challenge.Start.Id, ct);
        Assert.False(wrong.Correct);
        Assert.Null(wrong.TargetId);
        Assert.Empty(wrong.Shares);
        var right = await arena.VerifyChallengeAsync(challenge.Mode, challenge.Seed, challenge.Target.Id, ct);
        Assert.True(right.Correct);
        Assert.Equal(challenge.Target.Id, right.TargetId);
        Assert.Equal(10000, right.Shares.Sum(s => s.ShareBp));
        await using var conn = new NpgsqlConnection(connection);
        await conn.OpenAsync(ct);
        var registered = await NpgsqlSubstrateReads.WitnessInventoryAsync(conn, ct);
        var roots = registered.Select(s => s.LineageHex ?? s.WitnessHex).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.All(right.Shares, s =>
        {
            Assert.Contains(s.WitnessId, roots);
            Assert.NotEqual(s.WitnessId, s.Label);
        });
        Assert.Equal(right.Shares.Count, right.Shares.Select(s => s.WitnessId).Distinct().Count());
    }

    [SkippableFact]
    public async Task WriterReadsTheWitnessedSenseInComponentOrder()
    {
        var connection = Environment.GetEnvironmentVariable("LAPLACE_TEST_CONNINFO");
        Skip.If(string.IsNullOrWhiteSpace(connection), "Requires the populated substrate.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        await using var db = NpgsqlDataSource.Create(connection);
        using var engine = new LaplaceEngineRuntime(LaplaceEngineRuntime.FormatLibpqConnInfo(connection));
        var runtime = new WriterRuntime(db.OpenConnectionAsync, null, null, null, null, null)
            { Editions = () => engine, Subjects = () => engine };
        var catalog = new WriterCatalog(runtime, new EditionStore(runtime));
        var choices = await catalog.OptionsAsync("sense", "dog", timeout.Token);
        var entry = Assert.Single(choices, c => c.Id == "41aae90dbdd94bce0620714c6ed28523");
        Assert.Equal(["dog", "eng", "i46360"], entry.Parts);
        Assert.Equal(Hash128.Merkle(0, entry.Parts.Select(Hash128.Text).ToArray()).ToHex(), entry.Id);
        var absent = await catalog.OptionsAsync("sense", "no-such-reading-98024d5941", timeout.Token);
        Assert.Empty(absent);
    }

    [SkippableFact]
    public async Task PlacementsMatchOrderedPartsAndPagedNavigation()
    {
        var connection = Environment.GetEnvironmentVariable("LAPLACE_TEST_CONNINFO");
        Skip.If(string.IsNullOrWhiteSpace(connection), "Requires the populated substrate.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var ct = timeout.Token;
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        string[] input = ["bookkeeping", "a dog", "dog", "bookkeeping", "犬"];
        var keys = input.Select(Hash128.Text).ToArray();
        var expected = new List<(int Ordinal, short Tier, string[] Parts, int Packed)>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT ordinal, tier, laplace_parts(path)::text[], ST_NPoints(path)
            FROM laplace_physicalities(ARRAY(SELECT laplace_text_id(s) FROM unnest($1::text[]) s))
            ORDER BY ordinal, tier
            """, db, tx))
        {
            cmd.Parameters.AddWithValue(input);
            await using var rows = await cmd.ExecuteReaderAsync(ct);
            while (await rows.ReadAsync(ct))
                expected.Add((checked((int)rows.GetInt64(0)) - 1, rows.GetInt16(1),
                    rows.GetFieldValue<string[]>(2), rows.GetInt32(3)));
        }
        Assert.Equal([0, 1, 2, 3], expected.Select(x => x.Ordinal));
        Assert.True(expected[0].Packed < expected[0].Parts.Length);
        string snapshot = await NpgsqlSubstrateReads.ExportSnapshotAsync(db, ct);
        using var engine = new LaplaceEngineRuntime(LaplaceEngineRuntime.FormatLibpqConnInfo(connection));
        var paths = engine.ReadPaths(keys, snapshot, ct).OrderBy(x => x.Ordinal).ThenBy(x => x.Tier).ToArray();
        Assert.Equal(expected.Count, paths.Length);
        for (int i = 0; i < paths.Length; i++)
        {
            Assert.Equal(expected[i].Ordinal, paths[i].Ordinal);
            Assert.Equal(keys[paths[i].Ordinal], paths[i].Entity);
            Assert.Equal(expected[i].Tier, paths[i].Tier);
            Assert.Equal(expected[i].Parts, paths[i].OrderedParts());
            Assert.Equal(expected[i].Packed, paths[i].Vertices.Length);
        }
        Assert.Equal(input, engine.Realize(keys, snapshot, ct).Select(x => x.Text));
        await using var client = new SubstrateClient(connection);
        var page = await client.ExploreBranchAsync(keys[0].ToHex(), 1, 3, ct);
        Assert.NotNull(page);
        Assert.Equal(expected[0].Packed, page.Total);
        Assert.Equal([2, 3, 4], page.Vertices.Select(v => v.Ordinal));
        Assert.Equal(paths[0].Vertices.Skip(1).Take(3).Select(v => (v.ChildId.ToHex(), v.Run)),
            page.Vertices.Select(v => (v.ChildIdHex, v.RunLength)));
        Assert.Null(await client.ExploreBranchAsync(keys[0].ToHex(), expected[0].Packed, 3, ct));
        var timer = Stopwatch.StartNew();
        var first = engine.Health(ct);
        output.WriteLine("Initial readiness {0} ms", timer.Elapsed.TotalMilliseconds);
        timer.Restart();
        var warm = engine.Health(ct);
        output.WriteLine("Repeated readiness {0} ms", timer.Elapsed.TotalMilliseconds);
        Assert.True(warm.RegistryReady && warm.MaskPresent && warm.Registrations > 0);
        Assert.Equal(first.Registrations, warm.Registrations);
    }
}
