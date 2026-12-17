using System.Text.Json;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

[Trait("Category", "RequiresNetwork")]
[Trait("Tier", "live")]
public sealed class ExploreBranchLiveTests
{
    // Use the same independent file readbacks as the Playwright graph checks.
    // Recipe revisions can change the witness and the collection for identical bytes.
    private static JsonElement Reading(string variable, string source, int files)
    {
        var path = Environment.GetEnvironmentVariable(variable);
        Assert.False(string.IsNullOrWhiteSpace(path), $"Set {variable} to the verify_riemann.py receipt for {source}.");
        var reading = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(path!));
        Assert.Equal(source, reading.GetProperty("source").GetString());
        Assert.Equal("laplace", reading.GetProperty("database").GetString());
        Assert.Equal(files, reading.GetProperty("files").GetInt32());
        Assert.Equal(files, reading.GetProperty("roots_matched").GetInt32());
        foreach (var field in new[] { "witness", "collection", "file_id", "syntax" })
            Assert.Matches("^[0-9a-f]{32}$", reading.GetProperty(field).GetString()!);
        return reading;
    }
    private const string Filename = "ccbc138d863fb016cd943dc606077cc1";

    [SkippableFact]
    public async Task GraphWalkRetainsPlacementsWitnessesAndSharedClaims()
    {
        var connection = Environment.GetEnvironmentVariable("LAPLACE_TEST_CONNINFO");
        Skip.If(string.IsNullOrWhiteSpace(connection), "Requires the published development corpora.");
        var edition = Reading("LAPLACE_DECEMBER_READING", "openai-erh-2026", 1089);
        var source = edition.GetProperty("witness").GetString()!;
        var collection = edition.GetProperty("collection").GetString()!;
        var earlier = Reading("LAPLACE_NOVEMBER_READING", "alpoge-rh-2026", 175191);
        await using var client = new SubstrateClient(connection);
        const string title = "ff647641f96b33b84ff03f637a133060";
        const string space = "00263ca9f57f7177f495e3711f8cdd59";
        var ct = CancellationToken.None;
        var direct = await client.ExploreConsensusGraphAsync(title, 1, 24, 256, ct);
        Assert.NotNull(direct);
        Assert.Equal(8, direct.Nodes.Count);
        Assert.Equal(10, direct.Edges.Count);
        Assert.Equal([2L,4L,6L,8L], direct.Edges.Where(e => e.TargetIdHex == space)
            .Select(e => e.Ordinal!.Value).Order().ToArray());
        Assert.All(direct.Edges, e => {
            Assert.Equal("path",e.Kind);
            Assert.Equal(0,e.Witnesses);
            Assert.Null(e.Matches);
        });
        Assert.Contains(direct.Edges, e => e.SourceIdHex == source && e.TargetIdHex == title && e.Said == 4);
        var graph = await client.ExploreConsensusGraphAsync(title, 4, 24, 256, ct);
        Assert.NotNull(graph);
        Assert.InRange(graph.Nodes.Count, 9, 256);
        Assert.Equal(4, graph.Nodes.Max(n => n.Hop));
        Assert.Contains(graph.Edges, e => e.SourceIdHex == source && e.TargetIdHex == collection);
        Assert.Contains(graph.Edges, e => e.SourceIdHex == collection && e.Hop == 3);
        Assert.Contains(graph.Edges, e => e.SourceIdHex == source && e.Kind == "attestation" && e.Matches > 0);
        Assert.Contains(graph.Edges, e => e.Kind == "consensus" && e.ClaimIdHex != null && e.Witnesses > 0);
        var shared = await client.ExploreConsensusGraphAsync("c571be75f55c80c2041192a5478e4c77",1,24,256,ct);
        Assert.NotNull(shared);
        Assert.Contains(shared.Edges, e => e.Kind == "attestation" && e.SourceIdHex == source && e.Witnesses >= 2);
        Assert.Contains(shared.Edges, e => e.Kind == "attestation" && e.SourceIdHex == earlier.GetProperty("witness").GetString());
        var reduced = await client.ExploreConsensusGraphAsync(title, 1, 2, 256, ct);
        Assert.NotNull(reduced);
        Assert.Equal(3,reduced.Nodes.Count);
        Assert.True(reduced.Truncated);
        var zero = await client.ExploreConsensusGraphAsync(title, 4, 0, 256, ct);
        Assert.NotNull(zero);
        Assert.Single(zero.Nodes);
        Assert.Empty(zero.Edges);
    }

    [SkippableFact]
    public async Task DeepWalkReachesTheManuscriptAndWitnessedRelationsBeyondTheCollectionPrefix()
    {
        var connection = Environment.GetEnvironmentVariable("LAPLACE_TEST_CONNINFO");
        Skip.If(string.IsNullOrWhiteSpace(connection), "Requires the published development corpora.");
        var edition = Reading("LAPLACE_DECEMBER_READING", "openai-erh-2026", 1089);
        var collection = edition.GetProperty("collection").GetString()!;
        var manuscript = edition.GetProperty("file_id").GetString()!;
        var ordinal = edition.GetProperty("ordinal").GetInt64();
        Assert.Equal("main.tex", edition.GetProperty("file").GetString());
        Assert.True(ordinal > 24);
        const string title = "ff647641f96b33b84ff03f637a133060";
        await using var client = new SubstrateClient(connection);
        foreach (var seed in new[] { title, manuscript })
        {
            var graph = await client.ExploreConsensusGraphAsync(seed, 8, 24, 1024, CancellationToken.None);
            Assert.NotNull(graph);
            Assert.True(graph.Truncated);
            Assert.InRange(graph.Nodes.Count, 2, 1024);
            Assert.All(graph.Nodes, n => Assert.InRange(n.Hop, 0, 8));
            var paper = Assert.Single(graph.Nodes, n => n.IdHex == manuscript);
            Assert.StartsWith("preprints/", paper.Label.TrimStart('/'));
            if (seed == title)
                Assert.Contains(graph.Edges, e => e.Kind == "path" && e.SourceIdHex == collection &&
                    e.TargetIdHex == manuscript && e.Ordinal == ordinal && e.Witnesses == 0 && e.Matches is null);
            var expected = seed == title
                ? new[] { "declaration signature", "implemented by", "imported module" }
                : new[] { "cites", "defines label", "formula" };
            foreach (var predicate in expected)
                Assert.Contains(graph.Edges, e => e.Kind == "consensus" && e.Type == predicate &&
                    e.ClaimIdHex != null && e.PredicateIdHex != null && e.Witnesses > 0 && e.Matches > 0);
        }
    }

    [SkippableFact]
    public async Task NavigateBeforeRealizingAndPreserveRepeatedChildren()
    {
        var connection = Environment.GetEnvironmentVariable("LAPLACE_TEST_CONNINFO");
        Skip.If(string.IsNullOrWhiteSpace(connection), "Set LAPLACE_TEST_CONNINFO for the published December corpus.");
        var edition = Reading("LAPLACE_DECEMBER_READING", "openai-erh-2026", 1089);
        Assert.Equal("main.tex", edition.GetProperty("file").GetString());
        Assert.Equal(1088, edition.GetProperty("ordinal").GetInt32());
        var source = edition.GetProperty("witness").GetString()!;
        var collection = edition.GetProperty("collection").GetString()!;
        var manuscript = edition.GetProperty("file_id").GetString()!;
        var syntax = edition.GetProperty("syntax").GetString()!;
        await using var client = new SubstrateClient(connection);
        var ct = CancellationToken.None;
        var sourceBranch = await client.ExploreBranchAsync(source, 0, 2, ct);
        Assert.NotNull(sourceBranch);
        Assert.Equal(collection, sourceBranch.Vertices[1].ChildIdHex);
        var last = await client.ExploreBranchAsync(collection, 1080, 24, ct);
        Assert.NotNull(last);
        Assert.Equal(1089, last.Total);
        Assert.Equal(manuscript, last.Vertices[^2].ChildIdHex);
        Assert.Equal(1089, last.Vertices[^1].Ordinal);
        Assert.Null(await client.ExploreBranchAsync(collection, 1089, 24, ct));

        var first = await client.ExploreBranchAsync(syntax, 0, 24, ct);
        Assert.NotNull(first);
        Assert.Equal(116, first.Total);
        Assert.Equal(24, first.Vertices.Count);
        Assert.Equal(Enumerable.Range(1, 24), first.Vertices.Select(v => v.Ordinal));
        var command = first.Vertices[0].ChildIdHex;
        var newline = first.Vertices[1].ChildIdHex;
        Assert.Equal(newline, first.Vertices[3].ChildIdHex);

        var up = await client.ExploreParentsAsync(manuscript, 0, 24, ct);
        Assert.NotNull(up);
        Assert.Contains(collection, up.ParentIds);
        var page = await client.ExploreParentsAsync(Filename, 0, 2, ct);
        var second = await client.ExploreParentsAsync(Filename, 1, 1, ct);
        Assert.NotNull(page);
        Assert.NotNull(second);
        Assert.True(page.HasMore);
        Assert.Equal(page.ParentIds[1], Assert.Single(second.ParentIds));

        var labels = await client.ExploreLabelsAsync(
            [syntax, manuscript, command, newline, Filename, Filename.ToUpperInvariant(), collection], 7, ct);
        Assert.NotNull(labels);
        Assert.Equal(6, labels.Count);
        Assert.Null(labels[syntax]);
        Assert.Null(labels[collection]);
        Assert.EndsWith("/build/main.tex", labels[manuscript]);
        Assert.Equal(@"\documentclass[11pt]{amsart}", labels[command]);
        Assert.Equal("\n", labels[newline]);
        Assert.Equal("ExtendedRiemannHypothesis.lean", labels[Filename]);

        var atoms = await client.ExploreLabelsAsync([command, newline], 0, ct);
        Assert.NotNull(atoms);
        Assert.Null(atoms[command]);
        Assert.Equal("\n", atoms[newline]);
        Assert.Null(await client.ExploreLabelsAsync([newline, "invalid"], 7, ct));
    }
}
