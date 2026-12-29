using System.Net;
using System.Net.Http.Json;
using Laplace.Api.Contracts;
using Laplace.Engine.Core;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class ExploreContractTests : IClassFixture<ExploreFactory>
{
    private readonly HttpClient _client;

    public ExploreContractTests(ExploreFactory factory) => _client = factory.CreateClient();

    [Theory]
    [InlineData(0, int.MaxValue, 1)]
    [InlineData(int.MaxValue, 0, 1)]
    [InlineData(int.MaxValue, 1, null)]
    [InlineData(9, 3, 29524)]
    [InlineData(30, 2, int.MaxValue)]
    [InlineData(31, 2, null)]
    public void GraphCapacityCountsEachLayerOrRequiresExplicitSize(int hops, int fanout, int? expected) =>
        Assert.Equal(expected, ExploreEndpoints.DeriveGraphNodeCapacity(hops, fanout));

    [Fact]
    public async Task ExploreCatalog_ReturnsShape()
    {
        using var response = await _client.GetAsync("/v1/explore/catalog");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ExploreCatalogResponse>();
        Assert.NotNull(body);
        Assert.NotEmpty(body!.Counts);
        Assert.NotEmpty(body.FeaturedRefs);
    }

    [Fact]
    public async Task ExploreResolve_Whale()
    {
        using var response = await _client.GetAsync("/v1/explore/resolve?reference=whale");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ExploreResolveResponse>();
        Assert.NotNull(body);
        Assert.Equal("whale", body!.Label);
        Assert.Equal(32, body.IdHex.Length);
    }

    [Fact]
    public async Task ExplorePreview_ReturnsTeaser()
    {
        using var resolve = await _client.GetAsync("/v1/explore/resolve?reference=whale");
        var hit = await resolve.Content.ReadFromJsonAsync<ExploreResolveResponse>();
        using var response = await _client.GetAsync($"/v1/explore/entities/{hit!.IdHex}/preview");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = await response.Content.ReadFromJsonAsync<ExploreEntityPreviewResponse>();
        Assert.NotNull(preview);
        Assert.NotEmpty(preview!.PreviewFacts);
    }

    [Fact]
    public async Task ExploreEntity_GatedWithBypass()
    {
        using var resolve = await _client.GetAsync("/v1/explore/resolve?reference=whale");
        var hit = await resolve.Content.ReadFromJsonAsync<ExploreResolveResponse>();
        using var response = await _client.GetAsync($"/v1/explore/entities/{hit!.IdHex}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = await response.Content.ReadFromJsonAsync<ExploreEntityDetailResponse>();
        Assert.NotNull(detail?.Entity);
        Assert.NotEmpty(detail!.Entity.ConsensusOut);
    }

    [Fact]
    public async Task ExploreNotFound_ReturnsAnchorNeighbors()
    {
        using var response = await _client.GetAsync("/v1/explore/notfound?reference=conflagurate");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ExploreNotFoundResponse>();
        Assert.NotNull(body);
        Assert.Equal("conflagurate", body!.Reference);
        Assert.Equal(32, body.WordIdHex.Length);
        Assert.False(body.Exists);
        Assert.Equal(4, body.Coord.Count);
        Assert.NotEmpty(body.Decomposition);
        Assert.NotEmpty(body.Neighbors);
        Assert.Contains(body.Neighbors, n => n.Axis == "geodesic");
    }

    [Fact]
    public async Task ExploreNotFound_RequiresReference()
    {
        using var response = await _client.GetAsync("/v1/explore/notfound");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("𐐀犬", "𐐨犬")]
    [InlineData("A猫", "A🐈猫")]
    [InlineData("犬犬", "犬")]
    [InlineData("é", "e")]
    [InlineData(" a ", " a")]
    public void NativeFormOrderKeepsEveryScalarAndIgnoresIdenticalReferences(string reference, string alternative)
    {
        var rows = LaplaceEngineAbi.RankForms(reference,
            [(reference, 100), (alternative, 1), (alternative, 2)]);
        Assert.Equal(new[] { 2, 1 }, rows.Select(r => r.Ordinal));
        Assert.All(rows, r => Assert.Equal(1, r.Edits));
    }

    [Fact]
    public async Task ExploreNotFound_SuggestsWitnessedEditNeighbor()
    {
        // The returned neighbor must also resolve to the same witnessed word.
        using var response = await _client.GetAsync("/v1/explore/notfound?reference=wale");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ExploreNotFoundResponse>();
        Assert.NotNull(body);
        Assert.Equal("whale", body!.DidYouMean);
        Assert.Contains(body.Suggestions, s => s.Surface == "whale" && s.Distance == 1);
    }

    [Fact]
    public async Task ExploreDecompose_ReturnsNodes()
    {
        using var response = await _client.PostAsJsonAsync("/v1/explore/decompose", new DecomposeRequest("hello world"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<DecomposeResponse>();
        Assert.NotNull(body);
        Assert.True(body!.Nodes.Count > 0);
    }


    [Theory]
    [InlineData("aa")]
    [InlineData("Laplace deployment validation.")]
    [InlineData("Ω𐀀")]
    public async Task ExploreStorageProof_ExposesExactCarrierAndPlacement(string text)
    {
        using var response = await _client.PostAsJsonAsync(
            "/v1/explore/storage-proof", new DecomposeRequest(text));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<StorageProofResponse>();
        Assert.NotNull(body);
        Assert.Equal(1_114_112, body!.AtomWindow);
        Assert.All(body.Invariants, invariant => Assert.True(invariant.Passed, invariant.ToString()));
        Assert.NotEmpty(body.Nodes);
        Assert.Contains(body.Nodes, n => n.IdHex == body.RootIdHex);
        Assert.Null(body.DatabasePerfcacheReceiptHex);
        Assert.NotNull(body.DatabasePerfcacheError);
        Assert.Null(body.PerfcacheAligned);

        var root = Assert.Single(body.Nodes, n => n.Ordinal == body.NaturalUnitOrdinal);
        Assert.Equal(32, root.HilbertHex.Length);
        Assert.InRange(root.Radius, 0.0, 1.000000000001);
        Assert.NotEmpty(root.PackedVertices);
        Assert.Equal(root.RealizedVertices.Count, root.PackedVertices.Sum(v => v.RunLength));

        foreach (var atom in body.Nodes.Where(n => n.Tier == 0))
        {
            Assert.NotNull(atom.Atom);
            Assert.NotNull(atom.DucetRank);
            Assert.InRange(atom.DucetRank!.Value, 0u, (uint)body.AtomWindow - 1);
            Assert.InRange(atom.Radius, 0.999999999999, 1.000000000001);
            var expected = CodepointPerfcache.LookupScalar(atom.Atom!.Value);
            Assert.Equal(Convert.ToHexStringLower(expected.Hash.ToBytes()), atom.IdHex);
            Assert.Equal(expected.CoordX, atom.X);
            Assert.Equal(expected.CoordY, atom.Y);
            Assert.Equal(expected.CoordZ, atom.Z);
            Assert.Equal(expected.CoordM, atom.M);
        }
    }

    [Theory]
    [InlineData(0x41)]
    [InlineData(0x3A9)]
    [InlineData(0xD800)]
    [InlineData(0xDBFF)]
    [InlineData(0xDC00)]
    [InlineData(0xDFFF)]
    [InlineData(0x10000)]
    public async Task ExploreUnicodePoint_UsesCompleteCodepointLookup(int scalar)
    {
        using var response = await _client.GetAsync($"/v1/explore/unicode/{scalar}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<UnicodePointResponse>();
        Assert.NotNull(body);
        var expected = CodepointPerfcache.LookupCodepoint((uint)scalar);
        Assert.Equal((uint)scalar, body.Codepoint);
        Assert.Equal(Convert.ToHexStringLower(expected.Hash.ToBytes()), body.IdHex);
        Assert.Equal(expected.CoordX, body.X);
        Assert.Equal(expected.CoordY, body.Y);
        Assert.Equal(expected.CoordZ, body.Z);
        Assert.Equal(expected.CoordM, body.M);
    }

    [Fact]
    public async Task ExploreEntity_AcceptsFullScanAndTreeWalkBounds_AndRejectsInvalidBounds()
    {
        using var resolve = await _client.GetAsync("/v1/explore/resolve?reference=whale");
        var hit = await resolve.Content.ReadFromJsonAsync<ExploreResolveResponse>();
        Assert.NotNull(hit);

        using var fullResp = await _client.GetAsync($"/v1/explore/entities/{hit!.IdHex}?full=true&hops=2&fanout=32&max_nodes=512");
        Assert.Equal(HttpStatusCode.OK, fullResp.StatusCode);
        var fullDetail = await fullResp.Content.ReadFromJsonAsync<ExploreEntityDetailResponse>();
        Assert.NotNull(fullDetail?.Entity);
        Assert.Equal(hit.IdHex, fullDetail!.Entity.IdHex);

        using var badLimit = await _client.GetAsync($"/v1/explore/entities/{hit.IdHex}?consensus_limit=-2");
        Assert.Equal(HttpStatusCode.BadRequest, badLimit.StatusCode);

        using var deep = await _client.GetAsync($"/v1/explore/entities/{hit.IdHex}?hops=9&fanout=3");
        Assert.Equal(HttpStatusCode.OK, deep.StatusCode);
        using var explicitSize = await _client.GetAsync($"/v1/explore/entities/{hit.IdHex}?hops=9&max_nodes=96");
        Assert.Equal(HttpStatusCode.OK, explicitSize.StatusCode);
        using var badHops = await _client.GetAsync($"/v1/explore/entities/{hit.IdHex}?hops=9");
        Assert.Equal(HttpStatusCode.BadRequest, badHops.StatusCode);

        using var exportResp = await _client.PostAsJsonAsync(
            $"/v1/explore/entities/{hit.IdHex}/export",
            new ExploreTrainingExportRequest(
                ConsensusLimit: -1,
                EvidenceLimit: -1,
                IncludeMembers: true,
                IncludePeers: true,
                Full: true,
                Hops: 2,
                Fanout: 32,
                MaxNodes: 512));
        Assert.Equal(HttpStatusCode.OK, exportResp.StatusCode);
        var exportDetail = await exportResp.Content.ReadFromJsonAsync<ExploreTrainingExportDetailResponse>();
        Assert.NotNull(exportDetail?.Export);
        Assert.Equal(hit.IdHex, exportDetail!.Export.IdHex);

        using var badExport = await _client.PostAsJsonAsync(
            $"/v1/explore/entities/{hit.IdHex}/export",
            new ExploreTrainingExportRequest(ConsensusLimit: -2));
        Assert.Equal(HttpStatusCode.BadRequest, badExport.StatusCode);

        // Pre-fanout graph filters: accept canonical families/tier/witness bounds and reject invalid ones loudly.
        using var filteredGraph = await _client.GetAsync(
            $"/v1/explore/entities/{hit.IdHex}/graph?hops=2&fanout=8&max_nodes=64&families=consensus&min_tier=1&max_tier=3&min_witnesses=2");
        Assert.Equal(HttpStatusCode.OK, filteredGraph.StatusCode);

        using var badFamily = await _client.GetAsync(
            $"/v1/explore/entities/{hit.IdHex}/graph?hops=2&fanout=8&families=unknown_plane");
        Assert.Equal(HttpStatusCode.BadRequest, badFamily.StatusCode);

        using var badTierOrder = await _client.GetAsync(
            $"/v1/explore/entities/{hit.IdHex}/graph?hops=2&fanout=8&min_tier=4&max_tier=1");
        Assert.Equal(HttpStatusCode.BadRequest, badTierOrder.StatusCode);

        using var badWitnesses = await _client.GetAsync(
            $"/v1/explore/entities/{hit.IdHex}/graph?hops=2&fanout=8&min_witnesses=-1");
        Assert.Equal(HttpStatusCode.BadRequest, badWitnesses.StatusCode);
    }
}
