using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Laplace.Api.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class EvidencePaginationTests : IClassFixture<GoldenFactory>
{
    private readonly GoldenFactory _factory;

    public EvidencePaginationTests(GoldenFactory factory) => _factory = factory;

    [Fact]
    public async Task EvidenceEndpointDisclosesTruncationAndPagesDeterministicallyAcrossBoundaries()
    {
        var substrate = Assert.IsType<FakeSubstrateClient>(_factory.Services.GetRequiredService<ISubstrateClient>());
        var all = Enumerable.Range(0, 41).Select(i => new LabeledEvidenceItem(
            TypeId: $"{i % 3:x32}",
            TypeLabel: i < 40 ? "hypernym" : "meronym",
            ObjectId: $"{1000 + i:x32}",
            ObjectLabel: $"obj_{i}",
            SourceId: null,
            SourceLabel: "WordNet",
            ContextId: null,
            Outcome: null,
            ObservationCount: null,
            EffMu: 1600m - i,
            WitnessCount: 2,
            ClaimId: $"{2000 + i:x32}")).ToArray();

        try
        {
            substrate.EvidenceOverride = (target, limit, offset, _) =>
            {
                var slice = all.Skip(offset).Take(limit).ToArray();
                bool truncated = all.Length > offset + limit;
                return Task.FromResult<EntityEvidence?>(new EntityEvidence(
                    "00112233445566778899aabbccddeeff",
                    target,
                    slice,
                    Offset: offset,
                    Limit: limit,
                    Truncated: truncated,
                    NextOffset: truncated ? offset + slice.Length : null));
            };

            using var client = _factory.CreateClient();

            // Page 1: 40 of 41 -> truncated=true, next_offset=40, meronym not yet visible.
            using var r1 = await client.GetAsync("/v1/evidence/dog?limit=40&offset=0");
            Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
            using var j1 = JsonDocument.Parse(await r1.Content.ReadAsStringAsync());
            Assert.Equal(40, j1.RootElement.GetProperty("loaded").GetInt32());
            Assert.True(j1.RootElement.GetProperty("truncated").GetBoolean());
            Assert.Equal(40, j1.RootElement.GetProperty("next_offset").GetInt32());

            // Page 2: remaining 1 claim (new relation "meronym" appearing on later page) -> truncated=false.
            using var r2 = await client.GetAsync("/v1/evidence/dog?limit=40&offset=40");
            Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
            using var j2 = JsonDocument.Parse(await r2.Content.ReadAsStringAsync());
            Assert.Equal(1, j2.RootElement.GetProperty("loaded").GetInt32());
            Assert.False(j2.RootElement.GetProperty("truncated").GetBoolean());
            Assert.False(j2.RootElement.TryGetProperty("next_offset", out _));
            Assert.Equal("meronym", j2.RootElement.GetProperty("evidence")[0].GetProperty("type_label").GetString());

            // Negative offset or limit -> 400 Bad Request.
            using var bad = await client.GetAsync("/v1/evidence/dog?limit=40&offset=-1");
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }
        finally
        {
            substrate.EvidenceOverride = null;
        }
    }
}
