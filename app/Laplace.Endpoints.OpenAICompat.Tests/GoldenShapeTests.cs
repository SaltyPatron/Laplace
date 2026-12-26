using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Laplace.Api.Contracts;
using Laplace.Endpoints.OpenAICompat.Auth;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;







public sealed partial class GoldenShapeTests : IClassFixture<GoldenFactory>
{
    private readonly HttpClient _client;
    private readonly GoldenFactory _factory;
    private readonly Dictionary<string,string> _quoteTenants = new();

    public GoldenShapeTests(GoldenFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }



    [Fact]
    public async Task Golden_Health()
    {
        using var response = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("health", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task HealthReady_WhenSubstrateSeeded_Returns200WithCounts()
    {
        using var response = await _client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("ready").GetBoolean());
        Assert.True(json.RootElement.GetProperty("substrate_reachable").GetBoolean());
        Assert.True(json.RootElement.GetProperty("perfcache_ready").GetBoolean());
        Assert.True(json.RootElement.GetProperty("entities").GetInt64() > 0);
        Assert.True(json.RootElement.GetProperty("consensus_relations").GetInt64() > 0);
    }

    [Fact]
    public async Task Golden_Models()
    {
        using var response = await _client.GetAsync("/v1/models");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("models", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Capabilities()
    {
        using var response = await _client.GetAsync("/v1/capabilities");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("capabilities", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UnknownApiRoute_ReturnsJson404_NotSpaHtml()
    {
        using var response = await _client.GetAsync("/v1/no/such/route");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.StartsWith("application/json", response.Content.Headers.ContentType?.ToString());

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("unknown_route", json.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task PrometheusMetrics_AreServed()
    {
        using var response = await _client.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("http_server", body);
    }

    [Fact]
    public async Task OpenApiDocument_IsServed()
    {
        using var response = await _client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("3.", json.RootElement.GetProperty("openapi").GetString());
        Assert.True(json.RootElement.GetProperty("paths").TryGetProperty("/v1/chat/completions", out _));
    }



    [Fact]
    public async Task Golden_Chat_InvalidJson()
    {
        using var response = await _client.PostAsync("/v1/chat/completions",
            new StringContent("not json", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        GoldenJson.Match("chat-invalid-json-400", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Chat_MissingModel()
    {
        using var response = await _client.PostAsJsonAsync("/v1/chat/completions", new
        {
            messages = new[] { new { role = "user", content = "hello" } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        GoldenJson.Match("chat-missing-model-400", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Chat_NoQuote()
    {
        using var response = await _client.PostAsJsonAsync("/v1/chat/completions", new
        {
            model = "laplace-converse-001",
            messages = new[] { new { role = "user", content = "what is a whale" } }
        });
        Assert.Equal(HttpStatusCode.PaymentRequired, response.StatusCode);
        GoldenJson.Match("chat-no-quote-402", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Chat_PendingQuote()
    {
        var quoteId = await CreateQuoteAsync("chat.completions", "golden-pending-tenant");
        using var response = await PostWithQuoteAsync("/v1/chat/completions", new
        {
            model = "laplace-converse-001",
            messages = new[] { new { role = "user", content = "what is a whale" } }
        }, quoteId);
        Assert.Equal(HttpStatusCode.PaymentRequired, response.StatusCode);
        GoldenJson.Match("chat-pending-quote-402", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Chat_Converse()
    {
        var quoteId = await ApproveQuoteAsync("chat.completions", "golden-chat-tenant", "evt_golden_chat");
        using var response = await PostWithQuoteAsync("/v1/chat/completions", new
        {
            model = "laplace-converse-001",
            messages = new[] { new { role = "user", content = "what is a whale" } }
        }, quoteId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("chat-converse-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Chat_ConsumesNewestUserTurn_NotTrailingAssistantContent()
    {
        var quoteId = await ApproveQuoteAsync("chat.completions", "role-routing-tenant", "evt_role_routing");
        using var response = await PostWithQuoteAsync("/v1/chat/completions", new
        {
            model = "laplace-converse-001",
            messages = new object[]
            {
                new { role = "user", content = "unknown-topic" },
                new { role = "assistant", content = "what is a whale" },
            }
        }, quoteId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal(0, (int?)body["metadata"]?["reply_rows"]);
        Assert.Equal(string.Empty, (string?)body["choices"]?[0]?["message"]?["content"]);
    }

    // The forward program answers under its firmware: a request that asks for another emission budget,
    // sampler, read shape, band, scope or language is told so before anything is billed, never ignored.
    [Theory]
    [InlineData("shape", "define")]
    [InlineData("bands", "[4]")]
    [InlineData("elaborate", "true")]
    [InlineData("language", "\"ja-JP\"")]
    [InlineData("top_k", "10")]
    [InlineData("window", "5")]
    public async Task Chat_RefusesWhatTheFirmwareGoverns(string control, string value)
    {
        var payload = new JsonObject
        {
            ["model"] = "laplace-converse-001",
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "whale" }),
            [control] = control == "shape" ? JsonValue.Create(value) : JsonNode.Parse(value),
        };
        using var response = await _client.PostAsJsonAsync("/v1/chat/completions", payload);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("unsupported_parameter", (string?)body["error"]?["code"]);
    }

    [Theory]
    [InlineData("laplace-converse-001", "top_p", 0.5)]
    [InlineData("laplace-completions-001", "top_p", 0.5)]
    public async Task Chat_RejectsControlsItsSelectedLaneDoesNotImplement(
        string model, string control, object value)
    {
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["content"] = "whale",
            }),
            [control] = JsonValue.Create(value),
        };

        using var response = await _client.PostAsJsonAsync("/v1/chat/completions", payload);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("unsupported_parameter", (string?)body["error"]?["code"]);
    }

    [Fact]
    public async Task Golden_Chat_Converse_Sse()
    {
        var quoteId = await ApproveQuoteAsync("chat.completions", "golden-chat-sse-tenant", "evt_golden_chat_sse");
        using var response = await PostWithQuoteAsync("/v1/chat/completions", new
        {
            model = "laplace-converse-001",
            stream = true,
            messages = new[] { new { role = "user", content = "what is a whale" } }
        }, quoteId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/event-stream", response.Content.Headers.ContentType?.ToString());
        GoldenJson.MatchNode("chat-converse-sse", await ReadSseAsync(response));
    }

    [Theory]
    [InlineData("laplace-converse-001")]
    [InlineData("laplace-completions-001")]
    public async Task ForwardAliases_PreserveExactSurfacesAcrossStreaming(string model)
    {
        var quote = await ApproveQuoteAsync("chat.completions", "forward-buffered-" + model, "evt_buffered_" + model);
        using var buffered = await PostWithQuoteAsync("/v1/chat/completions", new
        {
            model,
            messages = new[] { new { role = "user", content = "whale" } }
        },quote);
        Assert.Equal(HttpStatusCode.OK,buffered.StatusCode);
        var body = JsonNode.Parse(await buffered.Content.ReadAsStringAsync())!;
        var content = (string?)body["choices"]?[0]?["message"]?["content"];
        Assert.Equal("the whale sings",content);

        var streamQuote = await ApproveQuoteAsync("chat.completions", "forward-stream-" + model, "evt_stream_" + model);
        using var streamed = await PostWithQuoteAsync("/v1/chat/completions", new
        {
            model, stream = true,
            messages = new[] { new { role = "user", content = "whale" } }
        },streamQuote);
        Assert.Equal(HttpStatusCode.OK,streamed.StatusCode);
        var events = await ReadSseAsync(streamed);
        var streamText = string.Concat(events.OfType<JsonObject>()
            .Select(e => (string?)e["choices"]?[0]?["delta"]?["content"]));
        Assert.Equal(content,streamText);
    }

    [Fact]
    public async Task Golden_Chat_Generate()
    {
        var quoteId = await ApproveQuoteAsync("chat.completions", "golden-gen-tenant", "evt_golden_gen");
        using var response = await PostWithQuoteAsync("/v1/chat/completions", new
        {
            model = "laplace-completions-001",
            messages = new[] { new { role = "user", content = "the whale" } }
        }, quoteId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("chat-generate-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Chat_UnknownModel()
    {
        // Exact-id routing (spec 34): an unknown model is a 400; no other model answers
        // in its place. Rejected before the billing gate, so no quote is needed.
        using var response = await _client.PostAsJsonAsync("/v1/chat/completions", new
        {
            model = "gpt-4o",
            messages = new[] { new { role = "user", content = "hello" } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        GoldenJson.Match("chat-unknown-model-400", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Chat_CodeModel_IsAdvertisedAndRequiresQuote()
    {
        using var modelsResponse = await _client.GetAsync("/v1/models");
        var models = JsonNode.Parse(await modelsResponse.Content.ReadAsStringAsync())!;
        Assert.Contains(models["data"]!.AsArray(),
            item => (string?)item?["id"] == "laplace-code-001");

        using var response = await _client.PostAsJsonAsync("/v1/chat/completions", new
        {
            model = "laplace-code-001",
            messages = new[] { new { role = "user", content = "write a program" } }
        });
        Assert.Equal(HttpStatusCode.PaymentRequired, response.StatusCode);
    }

    [Fact]
    public async Task Golden_Chat_Converse_EmptyConsensus()
    {
        // Empty consensus is reported truthfully: empty content, reply_rows 0 —
        // no canned assistant prose (spec 34).
        var quoteId = await ApproveQuoteAsync("chat.completions", "golden-empty-tenant", "evt_golden_empty");
        using var response = await PostWithQuoteAsync("/v1/chat/completions", new
        {
            model = "laplace-converse-001",
            session = "golden-empty-session",
            messages = new[] { new { role = "user", content = "tell me about unknown-topic" } }
        }, quoteId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("chat-converse-empty-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task EmptyStreamDoesNotReportAnUnwrittenResponseWitness()
    {
        var quoteId = await ApproveQuoteAsync("chat.completions", "empty-stream-tenant", "evt_empty_stream");
        using var response = await PostWithQuoteAsync("/v1/chat/completions", new
        {
            model = "laplace-converse-001", stream = true,
            messages = new[] { new { role = "user", content = "tell me about unknown-topic" } }
        }, quoteId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var events = await ReadSseAsync(response);
        var proof = Assert.Single(events.OfType<JsonObject>()
            .Select(e => e["laplace"]?["forward_proof"]).OfType<JsonObject>());
        Assert.False((bool)proof["witnessed"]!);
        Assert.StartsWith("unresolved", (string?)proof["disposition"]);
        Assert.Empty(proof["steps"]!.AsArray());
        Assert.Null(proof["turn_id"]);
    }

    [Fact]
    public async Task Chat_SessionKey_RoundTripsOnHeaderAndMetadata()
    {
        var quoteId = await ApproveQuoteAsync("chat.completions", "golden-sess-tenant", "evt_golden_sess");
        using var response = await PostWithQuoteAsync("/v1/chat/completions", new
        {
            model = "laplace-converse-001",
            session = "sess-continuation-1",
            messages = new[] { new { role = "user", content = "what is a whale" } }
        }, quoteId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("sess-continuation-1", Assert.Single(response.Headers.GetValues("X-Laplace-Session")));
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("sess-continuation-1", (string?)body["metadata"]?["session"]);
    }

    [Fact]
    public async Task Chat_InvalidSessionKey_400()
    {
        using var response = await _client.PostAsJsonAsync("/v1/chat/completions", new
        {
            model = "laplace-converse-001",
            session = "bad session!",
            messages = new[] { new { role = "user", content = "hello" } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("invalid_session", (string?)body["error"]?["code"]);
    }

    [Fact]
    public async Task Chat_ReadOnlyBodyAndHeader_SkipWitnessingAndFailLoudOnInvalidValues()
    {
        var turns = (RecordingConversationTurns)_factory.Services.GetRequiredService<IConversationTurns>();
        var quoteBody = await ApproveQuoteAsync("chat.completions", "golden-ro-body-tenant", "evt_golden_ro_body");
        using (var resp = await PostWithQuoteAsync("/v1/chat/completions", new
        {
            model = "laplace-converse-001",
            read_only = true,
            messages = new[] { new { role = "user", content = "read-only body check" } }
        }, quoteBody))
        {
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var body = JsonNode.Parse(await resp.Content.ReadAsStringAsync())!;
            var proof = body["metadata"]?["laplace"]?["forward_proof"]!;
            Assert.False((bool)proof["witnessed"]!);
            Assert.Null(proof["turn_id"]);
        }
        Assert.Contains(turns.Requests, r => r.Prompt == "read-only body check" && r.ReadOnly);

        var quoteHdr = await ApproveQuoteAsync("chat.completions", "golden-ro-hdr-tenant", "evt_golden_ro_hdr");
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model = "laplace-converse-001",
                messages = new[] { new { role = "user", content = "read-only header check" } }
            })
        })
        {
            req.Headers.Add("X-Laplace-Quote-Id", quoteHdr);
            req.Headers.Add("X-Laplace-Tenant", _quoteTenants[quoteHdr]);
            req.Headers.Add(InferenceEndpoints.ReadOnlyHeader, "true");
            using var resp = await _client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var body = JsonNode.Parse(await resp.Content.ReadAsStringAsync())!;
            Assert.False((bool)body["metadata"]!["laplace"]!["forward_proof"]!["witnessed"]!);
        }
        Assert.Contains(turns.Requests, r => r.Prompt == "read-only header check" && r.ReadOnly);

        using (var badReq = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model = "laplace-converse-001",
                messages = new[] { new { role = "user", content = "invalid header check" } }
            })
        })
        {
            badReq.Headers.Add(InferenceEndpoints.ReadOnlyHeader, "maybe");
            using var badResp = await _client.SendAsync(badReq);
            Assert.Equal(HttpStatusCode.BadRequest, badResp.StatusCode);
        }

        using (var conflictReq = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model = "laplace-converse-001",
                read_only = true,
                messages = new[] { new { role = "user", content = "conflict header check" } }
            })
        })
        {
            conflictReq.Headers.Add(InferenceEndpoints.ReadOnlyHeader, "false");
            using var conflictResp = await _client.SendAsync(conflictReq);
            Assert.Equal(HttpStatusCode.BadRequest, conflictResp.StatusCode);
        }
    }

    [Fact]
    public async Task Golden_Chat_Generate_Sse()
    {
        var quoteId = await ApproveQuoteAsync("chat.completions", "golden-gen-sse-tenant", "evt_golden_gen_sse");
        using var response = await PostWithQuoteAsync("/v1/chat/completions", new
        {
            model = "laplace-completions-001",
            stream = true,
            messages = new[] { new { role = "user", content = "the whale" } }
        }, quoteId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.MatchNode("chat-generate-sse", await ReadSseAsync(response));
    }

    [Fact]
    public async Task Chat_Generate_Sse_MidStreamFailure_EmitsErrorFrameThenDone()
    {
        var quoteId = await ApproveQuoteAsync("chat.completions", "stream-error-tenant", "evt_stream_error");
        using var response = await PostWithQuoteAsync("/v1/chat/completions", new
        {
            model = "laplace-completions-001",
            stream = true,
            messages = new[] { new { role = "user", content = "trigger-stream-error please" } }
        }, quoteId);


        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var events = await ReadSseAsync(response);

        var errorFrame = events.FirstOrDefault(e => e is JsonObject o && o.ContainsKey("error"));
        Assert.NotNull(errorFrame);
        Assert.Equal("stream_failed", errorFrame!["error"]!["code"]!.GetValue<string>());
        Assert.Equal("[DONE]", events[^1]!.GetValue<string>());
    }

    [Fact]
    public async Task Golden_Completions_MissingPrompt()
    {
        using var response = await _client.PostAsJsonAsync("/v1/completions", new
        {
            model = "laplace-completions-001"
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        GoldenJson.Match("completions-missing-prompt-400", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Completions_NoQuote()
    {
        using var response = await _client.PostAsJsonAsync("/v1/completions", new
        {
            model = "laplace-completions-001",
            prompt = "the whale"
        });
        Assert.Equal(HttpStatusCode.PaymentRequired, response.StatusCode);
        GoldenJson.Match("completions-no-quote-402", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Completions()
    {
        var quoteId = await ApproveQuoteAsync("completions", "golden-cmpl-tenant", "evt_golden_cmpl");
        using var response = await PostWithQuoteAsync("/v1/completions", new
        {
            model = "laplace-completions-001",
            prompt = "the whale"
        }, quoteId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("completions-200", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("logprobs", "1")]
    [InlineData("echo", "true")]
    public async Task Completions_RefusesWhatTheFirmwareGoverns(string control, string value)
    {
        var payload = new JsonObject
        {
            ["model"] = "laplace-completions-001",
            ["prompt"] = "the whale",
            [control] = JsonNode.Parse(value),
        };
        using var response = await _client.PostAsJsonAsync("/v1/completions", payload);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("unsupported_parameter", (string?)body["error"]?["code"]);
    }

    [Fact]
    public async Task Golden_Completions_Sse()
    {
        var quoteId = await ApproveQuoteAsync("completions", "golden-cmpl-sse-tenant", "evt_golden_cmpl_sse");
        using var response = await PostWithQuoteAsync("/v1/completions", new
        {
            model = "laplace-completions-001",
            prompt = "the whale",
            stream = true
        }, quoteId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.MatchNode("completions-sse", await ReadSseAsync(response));
    }



    [Fact]
    public async Task Golden_Embeddings_MissingInput()
    {
        using var response = await _client.PostAsJsonAsync("/v1/embeddings", new
        {
            model = "laplace-embed-form-001"
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        GoldenJson.Match("embeddings-missing-input-400", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Embeddings_MeaningModel_ReturnsFormVectorAndMeaningNeighbors()
    {
        var quoteId = await ApproveQuoteAsync("embeddings", "embed-tenant", "evt_embed");
        using var response = await PostWithQuoteAsync("/v1/embeddings", new
        {
            model = "laplace-embed-meaning-001",
            input = "whale"
        }, quoteId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("list", json.RootElement.GetProperty("object").GetString());
        var item = json.RootElement.GetProperty("data")[0];

        Assert.Equal(5, item.GetProperty("embedding").GetArrayLength());
        var lap = item.GetProperty("laplace");
        Assert.True(lap.GetProperty("resolved").GetBoolean());
        Assert.True(lap.TryGetProperty("form", out _));

        Assert.True(lap.GetProperty("meaning").GetArrayLength() > 0);
        Assert.Equal("IS_A", lap.GetProperty("meaning")[0].GetProperty("relation").GetString());
    }

    [Fact]
    public async Task Embeddings_FormModel_OmitsMeaningLevel()
    {
        var quoteId = await ApproveQuoteAsync("embeddings", "embed-form-tenant", "evt_embed_form");
        using var response = await PostWithQuoteAsync("/v1/embeddings", new
        {
            model = "laplace-embed-form-001",
            input = "whale"
        }, quoteId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var item = json.RootElement.GetProperty("data")[0];
        Assert.Equal(5, item.GetProperty("embedding").GetArrayLength());

        Assert.False(item.GetProperty("laplace").TryGetProperty("meaning", out _));
    }

    [Fact]
    public async Task Rerank_RanksCandidatesByDeterministicFrechetAndConstituentOverlap()
    {
        var quoteId = await ApproveQuoteAsync("embeddings", "rerank-tenant", "evt_rerank");
        using var response = await PostWithQuoteAsync("/v1/rerank", new
        {
            model = "laplace-rerank-001",
            query = "public static double Frechet(ReadOnlySpan<double> p, ReadOnlySpan<double> q)",
            documents = new[]
            {
                "unrelated text about cooking pasta",
                "public static double Frechet(ReadOnlySpan<double> p, ReadOnlySpan<double> q)",
                "double math4d_frechet(const double* p, size_t np, const double* q, size_t nq)"
            },
            top_n = 2
        }, quoteId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("list", json.RootElement.GetProperty("object").GetString());
        Assert.Equal("laplace-rerank-001", json.RootElement.GetProperty("model").GetString());
        var results = json.RootElement.GetProperty("results");
        Assert.Equal(2, results.GetArrayLength());

        // Exact match at index 1 must rank first with relevance_score 1.0 and frechet_distance 0.0.
        var top = results[0];
        Assert.Equal(1, top.GetProperty("index").GetInt32());
        Assert.Equal(1.0, top.GetProperty("relevance_score").GetDouble(), precision: 5);
        Assert.Equal(0.0, top.GetProperty("laplace").GetProperty("frechet_distance").GetDouble(), precision: 5);

        // Second result should be the related C signature at index 2 rather than the unrelated cooking text at index 0.
        var second = results[1];
        Assert.Equal(2, second.GetProperty("index").GetInt32());
        Assert.True(second.GetProperty("relevance_score").GetDouble() > 0.0);
    }



    [Fact]
    public async Task Golden_Evidence()
    {
        using var response = await _client.GetAsync("/v1/evidence/whale?limit=5");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("evidence-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Evidence_NotFound()
    {
        using var response = await _client.GetAsync("/v1/evidence/unknown-word");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        GoldenJson.Match("evidence-404", await response.Content.ReadAsStringAsync());
    }



    [Fact]
    public async Task Golden_Audit_NoQuote()
    {
        using var response = await _client.PostAsJsonAsync("/v1/audit/report", new { scope = "summary" });
        Assert.Equal(HttpStatusCode.PaymentRequired, response.StatusCode);
        GoldenJson.Match("audit-no-quote-402", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Audit_Report()
    {
        var quoteId = await ApproveQuoteAsync("audit.deep_report", "golden-audit-tenant", "evt_golden_audit");
        using var response = await PostWithQuoteAsync("/v1/audit/report", new
        {
            scope = "full",
            include_evidence = true,
            include_consensus = true,
            include_convergence = true,
            academic = true
        }, quoteId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("audit-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Visualization()
    {
        var quoteId = await ApproveQuoteAsync("visualization.deep_export", "golden-viz-tenant", "evt_golden_viz");
        using var response = await PostWithQuoteAsync("/v1/visualizations/substrate", new
        {
            limit = 10,
            include_geometry = true,
            include_evidence = true
        }, quoteId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("viz-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Explain_InvalidDepth()
    {
        using var response = await _client.PostAsJsonAsync("/v1/explain/report", new
        {
            prompt = "whale",
            depth = 0,
            beam = 0
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        GoldenJson.Match("explain-invalid-depth-400", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Explain_Report()
    {
        var quoteId = await ApproveQuoteAsync("explain.trace", "golden-explain-tenant", "evt_golden_explain");
        using var response = await PostWithQuoteAsync("/v1/explain/report", new
        {
            prompt = "whale",
            depth = 2,
            beam = 2,
            academic = true
        }, quoteId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("explain-200", await response.Content.ReadAsStringAsync());
    }



    [Fact]
    public async Task Golden_Billing_Catalog()
    {
        using var response = await _client.GetAsync("/v1/billing/catalog");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("billing-catalog", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Billing_Products()
    {
        using var response = await _client.GetAsync("/v1/billing/products");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("billing-products", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Billing_Plans()
    {
        using var response = await _client.GetAsync("/v1/billing/plans");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("billing-plans", await response.Content.ReadAsStringAsync());
    }



    [Fact]
    public async Task Golden_Preflight()
    {
        using var response = await _client.PostAsJsonAsync("/v1/billing/preflight", new
        {
            service_id = "chat.completions",
            units = 1,
            tenant = "golden-preflight-tenant"
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("preflight-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Preflight_UnknownService()
    {
        using var response = await _client.PostAsJsonAsync("/v1/billing/preflight", new
        {
            service_id = "no.such.service",
            units = 1,
            tenant = "golden-preflight-tenant"
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        GoldenJson.Match("preflight-unknown-service-400", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_PlanSubscribe()
    {
        using var response = await _client.PostAsJsonAsync("/v1/billing/plans/studio/subscribe", new
        {
            tenant = "golden-plan-tenant"
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("plan-subscribe-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_PlanSubscribe_Unknown()
    {
        using var response = await _client.PostAsJsonAsync("/v1/billing/plans/no-such-plan/subscribe", new
        {
            tenant = "golden-plan-tenant"
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        GoldenJson.Match("plan-subscribe-unknown-400", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Webhook_ApproveQuote()
    {
        var quoteId = await CreateQuoteAsync("audit.report", "golden-webhook-tenant");
        using var response = await PostStripeWebhookAsync(await WebhookEnvelopeAsync(
            "evt_golden_webhook", "golden-webhook-tenant", "audit.report", quoteId, subscription: null));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("webhook-approve-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Quote_Lifecycle()
    {
        var quoteId = await ApproveQuoteAsync("audit.report", "golden-quote-tenant", "evt_golden_quote");
        using var other = await GetWithTenantAsync($"/v1/billing/quotes/{quoteId}", "other-tenant");
        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
        GoldenJson.Match("quote-not-found-400", await other.Content.ReadAsStringAsync());
        using var fetched = await GetWithTenantAsync($"/v1/billing/quotes/{quoteId}", "golden-quote-tenant");
        Assert.True(fetched.Headers.CacheControl?.NoStore);
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
        GoldenJson.Match("quote-get-200", await fetched.Content.ReadAsStringAsync());

        using var missing = await _client.GetAsync("/v1/billing/quotes/q_does_not_exist");
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        GoldenJson.Match("quote-not-found-400", await missing.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Entitlements_And_Consume()
    {
        const string tenant = "golden-entitlement-tenant";
        var quoteId = await CreateQuoteAsync("plan.studio", tenant);
        var periodStart = DateTimeOffset.UtcNow.AddDays(-1);
        _factory.Services.GetRequiredService<TestStripeSubscriptions>().Set(
            _factory.Services, "sub_golden_entitlement", tenant, "plan.studio",
            "cus_evt_golden_entitlement", periodStart, periodStart.AddDays(30));
        using var activate = await PostStripeWebhookAsync(await WebhookEnvelopeAsync(
            "evt_golden_entitlement", tenant, "plan.studio", quoteId, subscription: "sub_golden_entitlement"));
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);

        using var entitlements = await GetWithTenantAsync("/v1/billing/entitlements", tenant);
        Assert.Equal(HttpStatusCode.OK, entitlements.StatusCode);
        GoldenJson.Match("entitlements-200", await entitlements.Content.ReadAsStringAsync());

        using var consume = await PostWithTenantAsync("/v1/billing/entitlements/consume",
            new { service_id = "synthesis", units = 10 }, tenant);
        Assert.Equal(HttpStatusCode.OK, consume.StatusCode);
        GoldenJson.Match("consume-200", await consume.Content.ReadAsStringAsync());

        using var denied = await PostWithTenantAsync("/v1/billing/entitlements/consume",
            new { service_id = "synthesis", units = 100000 }, tenant);
        Assert.Equal(HttpStatusCode.PaymentRequired, denied.StatusCode);
        GoldenJson.Match("consume-402", await denied.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_CatalogSync_Unconfigured()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/billing/catalog/sync");
        request.Headers.Add(OperatorAuth.TokenHeader, GoldenFactory.OperatorToken);
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("catalog-sync-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Usage()
    {
        const string tenant = "golden-usage-tenant";
        var quoteId = await ApproveQuoteAsync("completions", tenant, "evt_golden_usage");
        using var execute = await PostWithQuoteAsync("/v1/completions", new
        {
            model = "laplace-completions-001",
            prompt = "the whale"
        }, quoteId);
        Assert.Equal(HttpStatusCode.OK, execute.StatusCode);

        using var usage = await GetWithTenantAsync("/v1/billing/usage", tenant);
        Assert.Equal(HttpStatusCode.OK, usage.StatusCode);
        GoldenJson.Match("usage-200", await usage.Content.ReadAsStringAsync());
    }



    [Fact]
    public async Task Golden_SynthesisQuote()
    {
        using var response = await _client.PostAsJsonAsync("/v1/billing/synthesis/quote", new
        {
            tenant = "golden-synthq-tenant",
            vocab_size = 32000,
            hidden_size = 512,
            num_layers = 4,
            num_heads = 8,
            intermediate_size = 2048
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("synthesis-quote-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_ExplainQuote()
    {
        using var response = await _client.PostAsJsonAsync("/v1/billing/explain/quote", new
        {
            tenant = "golden-explainq-tenant",
            prompt = "why is the sky blue",
            depth = 4,
            beam = 4,
            academic = true
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("explain-quote-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_AuditQuote()
    {
        using var response = await _client.PostAsJsonAsync("/v1/billing/audit/quote", new
        {
            tenant = "golden-auditq-tenant",
            scope = "full",
            include_evidence = true,
            include_consensus = true,
            include_convergence = true,
            academic = true
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("audit-quote-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_VisualizationQuote()
    {
        using var response = await _client.PostAsJsonAsync("/v1/billing/visualization/quote", new
        {
            tenant = "golden-vizq-tenant",
            nodes = 100,
            edges = 250,
            include_geometry = true,
            include_evidence = true,
            interactive = true
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("visualization-quote-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_RecipeQuote()
    {
        using var response = await _client.PostAsJsonAsync("/v1/billing/recipe/quote", new
        {
            tenant = "golden-recipeq-tenant",
            action = "export",
            content_items = 2500,
            commercial = true,
            private_export = true
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("recipe-quote-200", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("?fresh=true")]
    public async Task Golden_Explore_Catalog(string query)
    {
        using var response = await _client.GetAsync("/v1/explore/catalog" + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("explore-catalog-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Explore_Resolve()
    {
        using var response = await _client.GetAsync("/v1/explore/resolve?reference=whale");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("explore-resolve-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Explore_Entity()
    {
        using var resolve = await _client.GetAsync("/v1/explore/resolve?reference=whale");
        var hit = await resolve.Content.ReadFromJsonAsync<ExploreResolveResponse>();
        var quoteId = await ApproveQuoteAsync("inspect", "golden-explore-entity-tenant", "evt_golden_explore_entity");
        using var response = await GetWithQuoteAsync($"/v1/explore/entities/{hit!.IdHex}", quoteId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("explore-entity-200", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Golden_Explore_Decompose()
    {
        using var response = await _client.PostAsJsonAsync("/v1/explore/decompose", new { text = "hello" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GoldenJson.Match("explore-decompose-200", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/mcp")]
    [InlineData("/v1/mcp")]
    public async Task Mcp_StreamableHttp_HostedInProcess_InitializesListsAndCallsTools(string route)
    {
        using var initResp = await _client.PostAsJsonAsync(route, new
        {
            jsonrpc = "2.0",
            id = 1,
            method = "initialize",
            @params = new
            {
                protocolVersion = "2025-03-26",
                capabilities = new { },
                clientInfo = new { name = "iis-test", version = "1.0" }
            }
        });
        Assert.Equal(HttpStatusCode.OK, initResp.StatusCode);
        Assert.True(initResp.Headers.TryGetValues("Mcp-Session-Id", out var sessionValues));
        var sessionId = Assert.Single(sessionValues);

        using var listReq = new HttpRequestMessage(HttpMethod.Post, route)
        {
            Content = JsonContent.Create(new { jsonrpc = "2.0", id = 2, method = "tools/list" })
        };
        listReq.Headers.Add("Mcp-Session-Id", sessionId);
        using var listResp = await _client.SendAsync(listReq);
        Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
        var listJson = JsonNode.Parse(await listResp.Content.ReadAsStringAsync())!;
        var toolNames = listJson["result"]!["tools"]!.AsArray()
            .Select(t => (string)t!["name"]!)
            .ToArray();
        Assert.Contains("embeddings", toolNames);
        Assert.Contains("rerank", toolNames);
        Assert.Contains("code_search", toolNames);

        using var rerankReq = new HttpRequestMessage(HttpMethod.Post, route)
        {
            Content = JsonContent.Create(new
            {
                jsonrpc = "2.0",
                id = 3,
                method = "tools/call",
                @params = new
                {
                    name = "rerank",
                    arguments = new
                    {
                        query = "public int Add(int a, int b)",
                        documents = new[]
                        {
                            "completely unrelated text about bananas",
                            "public int Add(int a, int b) => a + b;"
                        }
                    }
                }
            })
        };
        rerankReq.Headers.Add("Mcp-Session-Id", sessionId);
        using var rerankResp = await _client.SendAsync(rerankReq);
        Assert.Equal(HttpStatusCode.OK, rerankResp.StatusCode);
        var rerankOuter = JsonNode.Parse(await rerankResp.Content.ReadAsStringAsync())!;
        var rerankText = (string)rerankOuter["result"]!["content"]![0]!["text"]!;
        var rerankInner = JsonNode.Parse(rerankText)!;
        Assert.Equal(1, (int)rerankInner["rows"]![0]!["index"]!);
    }



    private async Task<string> CreateQuoteAsync(string serviceId, string tenant)
    {
        using var response = await _client.PostAsJsonAsync("/v1/billing/preflight", new
        {
            service_id = serviceId,
            units = 1,
            tenant
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var quoteId = json.RootElement.GetProperty("quote_id").GetString()!;
        _quoteTenants.Add(quoteId,tenant);
        return quoteId;
    }

    private async Task<string> ApproveQuoteAsync(string serviceId, string tenant, string eventId)
    {
        var quoteId = await CreateQuoteAsync(serviceId, tenant);
        using var webhook = await PostStripeWebhookAsync(await WebhookEnvelopeAsync(eventId, tenant, serviceId, quoteId, subscription: null));
        Assert.Equal(HttpStatusCode.OK, webhook.StatusCode);
        return quoteId;
    }

    private async Task<string> WebhookEnvelopeAsync(string eventId, string tenant, string serviceId, string quoteId, string? subscription)
    {
        var sessionId = $"cs_{eventId}";
        await WebhookTestEvents.BindCheckoutAsync(_factory.Services, quoteId, sessionId);
        return WebhookTestEvents.PaidCheckout(eventId, tenant, serviceId, quoteId, sessionId, subscription);
    }

    private async Task<HttpResponseMessage> PostStripeWebhookAsync(string payload)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/billing/webhooks/stripe")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Stripe-Signature", SignedWebhookFactory.Sign(payload));
        return await _client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> GetWithQuoteAsync(string path, string quoteId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Laplace-Quote-Id", quoteId);
        request.Headers.Add("X-Laplace-Tenant", _quoteTenants[quoteId]);
        return await _client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> PostWithQuoteAsync(string path, object payload, string quoteId)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Add("X-Laplace-Quote-Id", quoteId);
        request.Headers.Add("X-Laplace-Tenant", _quoteTenants[quoteId]);
        return await _client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> GetWithTenantAsync(string path, string tenant)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Laplace-Tenant", tenant);
        return await _client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> PostWithTenantAsync(string path, object payload, string tenant)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Add("X-Laplace-Tenant", tenant);
        return await _client.SendAsync(request);
    }





    private static async Task<JsonArray> ReadSseAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        var events = new JsonArray();
        foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.StartsWith("data: ", StringComparison.Ordinal)) continue;
            var payload = line["data: ".Length..].Trim();
            if (payload == "[DONE]")
                events.Add("[DONE]");
            else
                events.Add(JsonNode.Parse(payload));
        }
        return events;
    }
}
