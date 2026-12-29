using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Laplace.Endpoints.OpenAICompat.Auth;
using Laplace.Engine.Core;
using Laplace.Mcp;
using Laplace.Native;

namespace Laplace.Endpoints.OpenAICompat;

internal static partial class McpEndpoints
{
    private static async Task<(bool Handled, string? Reply)> TryHandleToolCallAsync(
        HttpContext context, McpSession session, McpSessionOwner owner, JsonObject message,
        string? method, CancellationToken ct)
    {
        if (method != "tools/call" || message["id"] is not { } id) return (false, null);
        if (id is JsonObject or JsonArray || id.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
            return (true, McpServer.ErrorReply(null, -32600, "invalid request id"));
        if (message["params"] is not JsonObject parameters ||
            ReadOptionalString(parameters, "name") is not { } name ||
            parameters["arguments"] is not (null or JsonObject))
            return (true, McpServer.ErrorReply(id.DeepClone(), -32602, "invalid tool arguments"));
        var args = parameters["arguments"] as JsonObject ?? new JsonObject();
        (bool, string) Refuse(string reason) => (true, ToolResultReply(id, reason, isError: true));

        var permission = name switch
        {
            "ingest" or "reindex" => PlatformPolicy.Ingest,
            "pipeline" or "source_status" => PlatformPolicy.Read,
            "op" when ReadOptionalString(args, "name") is { } op => PlatformPolicy.ForOperation(op),
            _ => null
        };
        if (permission is not null && owner.Kind is not ("operator" or "dev"))
        {
            if (owner.Kind != "browser" ||
                !await context.RequestServices.GetRequiredService<PlatformAuthorization>().AllowsAsync(context, permission, ct))
                return Refuse($"platform_permission_required ({permission})");
        }

        var tenant = owner.Kind is "operator" or "mcp"
            ? new TenantContext(owner.Workspace, owner.Kind, TenantContext.NoClaims)
            : await context.RequestServices.GetRequiredService<ITenantResolver>().ResolveAsync(context, ct);
        if (name == "contrast")
        {
            var read = AuthorityScopePolicy.Resolve(context.Request, tenant, (uint)LaplaceNative.LP_CAP_READ, false);
            if (!read.Allowed) return Refuse(read.ErrorCode!);
            if (session.Substrate is not { } substrate) return Refuse("Substrate comparison is unavailable.");
            try
            {
                var result = await Task.Run(() => substrate.Contrast(args, read.Scope), ct);
                return (true, ToolResultReply(id, result.Text, isError: result.IsError));
            }
            catch (InvalidOperationException comparisonError) { return Refuse(comparisonError.Message); }
            catch (EntryPointNotFoundException) { return Refuse("The installed engine lacks contrast support."); }
        }
        bool attests = name is "feedback" or "witness";
        if (name != "chat")
        {
            if (attests || context.Request.Headers.ContainsKey(AuthorityScopePolicy.ScopeHeader)
                        || context.Request.Headers.ContainsKey(AuthorityScopePolicy.WitnessesHeader))
            {
                var scope = AuthorityScopePolicy.Resolve(context.Request, tenant,
                    (uint)(attests ? LaplaceNative.LP_CAP_ATTEST : LaplaceNative.LP_CAP_READ), attests);
                if (!scope.Allowed) return Refuse(scope.ErrorCode!);
                if (scope.Scope.Witnesses is { Count: > 0 })
                    return Refuse("This tool does not support a restricted witness set.");
            }
            if (name == "recall" && !args.ContainsKey("session"))
            {
                args["session"] = session.Id;
                if (parameters["arguments"] is null) parameters["arguments"] = args;
            }
            return (false, null);
        }

        if (ReadOptionalString(args, "prompt") is not { } prompt || string.IsNullOrWhiteSpace(prompt))
            return Refuse("chat requires a prompt");
        if (args.Any(p => p.Key is not ("prompt" or "firmware" or "session" or "read_only" or "seed" or "temperature" or "envelope")))
            return Refuse("Unsupported chat argument. The transport supplies the participant identity.");
        if (args.ContainsKey("firmware") && ReadOptionalString(args, "firmware") is null)
            return Refuse("Invalid firmware profile.");
        var clock = Stopwatch.StartNew();
        var (firmware, path, error) = InferenceEndpoints.ResolveFirmwareSelection(ReadOptionalString(args, "firmware"), "program");
        if (error is not null) return Refuse($"Invalid text firmware. Available profiles include {ValidFirmwareList()}.");
        var key = args.ContainsKey("session") ? ReadOptionalString(args, "session") : session.Id;
        if (!ConversationContent.IsValidIdentifier(key)) return Refuse("invalid_session");
        bool readOnly = false;
        long seed = -1;
        double temperature = -1;
        if (args.ContainsKey("read_only") && (args["read_only"] is not JsonValue ro || !ro.TryGetValue(out readOnly)))
            return Refuse("read_only must be a boolean");
        if (args.ContainsKey("seed") && (args["seed"] is not JsonValue sv || !sv.TryGetValue(out seed) || seed < 0))
            return Refuse("seed must be a nonnegative integer");
        if (args.ContainsKey("temperature") && (args["temperature"] is not JsonValue tv ||
            !tv.TryGetValue(out temperature) || !double.IsFinite(temperature) || temperature is < 0 or > 2))
            return Refuse("temperature must be between 0 and 2");

        var required = readOnly ? LaplaceNative.LP_CAP_READ : LaplaceNative.LP_CAP_READ | LaplaceNative.LP_CAP_ATTEST;
        var authority = AuthorityScopePolicy.Resolve(context.Request, tenant, (uint)required, !readOnly);
        if (!authority.Allowed) return Refuse(authority.ErrorCode!);
        string? preset = null;
        if (args.ContainsKey("envelope"))
        {
            preset = ReadOptionalString(args, "envelope");
            if (string.IsNullOrWhiteSpace(preset) ||
                !EnvelopeBudgetPolicy.TryParsePreset(preset, out int requested, out _))
                return Refuse("Invalid compute envelope preset.");
            if (context.Request.Headers.TryGetValue(EnvelopeBudgetPolicy.PresetHeader, out var header) &&
                (!EnvelopeBudgetPolicy.TryParsePreset(header.ToString(), out int configured, out _) ||
                 configured != requested))
                return Refuse("The compute preset conflicts with the transport envelope.");
        }
        var envelope = EnvelopeBudgetPolicy.Resolve(context.Request, preset);
        if (!envelope.Valid) return Refuse(envelope.ErrorCode!);
        var turns = context.RequestServices.GetRequiredService<IConversationTurns>();
        if (turns.Unavailable is not null) return Refuse("Conversation turn service is unavailable.");
        var turn = new EngineTurnRequest(
            FirmwarePath: path, ModelName: firmware, Prompt: prompt, User: owner.Participant, Session: key,
            ReadOnly: readOnly, Temperature: temperature, Seed: seed, Authority: authority.Scope, Envelope: envelope.Envelope);

        var billing = context.RequestServices.GetRequiredService<IBillingOrchestrator>();
        var gate = await billing.EnsureExecutableAsync(AppComposition.ResolveQuoteId(context.Request) ?? "",
            tenant.TenantId, "chat.completions", ct);
        if (!gate.Allowed) return Refuse(gate.Code);
        if (gate.Quote is not null) await billing.MarkConsumedAndRecordAsync(gate.Quote, ct);

        var turnStart = Stopwatch.GetTimestamp();
        var receipt = await turns.TurnAsync(turn, envelope.PresetName, envelope.EstimatedUs, null, ct);
        var turnMs = Stopwatch.GetElapsedTime(turnStart).TotalMilliseconds;
        var abi = receipt.AbiResult;
        if (gate.Quote is not null && abi?.Shares is { Count: > 0 } shares)
            await billing.RecordRoyaltiesAsync(gate.Quote, BillingOrchestrator.FromWitnessShares(shares), ct);
        var obj = new JsonObject
        {
            ["reply"] = receipt.Response,
            ["prompt_id"] = receipt.PromptId,
            ["response_id"] = receipt.ResponseId,
            ["turn_id"] = receipt.TurnId,
            ["disposition"] = receipt.Disposition,
            ["witnessed"] = receipt.Witnessed,
            ["firmware"] = firmware,
            ["firmware_id"] = abi?.FirmwareId.ToHex(),
            ["program_id"] = abi?.ProgramId.ToHex(),
            ["decision_id"] = abi?.DecisionId.ToHex(),
            ["top_salience"] = abi?.TopSalience,
            ["mean_confidence"] = abi?.MeanConfidence,
            ["wall_us"] = abi?.Work.wall_us,
            ["db_probes"] = abi?.Work.db_probes,
            ["rows_scanned"] = abi?.Work.rows_scanned,
            ["work"] = abi is null ? null : JsonSerializer.SerializeToNode(
                ForwardProofHelper.WorkFromAbi(abi.Work, envelope.PresetName, envelope.EstimatedUs),
                JsonSerializerOptions.Default),
            ["quote_id"] = gate.Quote?.QuoteId,
            ["turn_ms"] = Math.Round(turnMs, 2),
            ["elapsed_ms"] = Math.Round(clock.Elapsed.TotalMilliseconds, 2)
        };
        return (true, ToolResultReply(id, obj.ToJsonString(JsonSerializerOptions.Default), isError: false));
    }
}
