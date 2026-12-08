using System.Security.Cryptography;
using Laplace.Api.Contracts;
using Laplace.Engine.Core;
using Laplace.Native;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed partial class ArenaService
{
    public async Task<ArenaCombineResponse> CombineAsync(string a, string b, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(a))
            throw new ArgumentException("Concept A must be non-empty.", nameof(a));
        if (string.IsNullOrWhiteSpace(b))
            throw new ArgumentException("Concept B must be non-empty.", nameof(b));

        var trimmedA = a.Trim();
        var trimmedB = b.Trim();

        var sideAInfo = await ResolveSideAsync(trimmedA, ct).ConfigureAwait(false);
        var sideBInfo = await ResolveSideAsync(trimmedB, ct).ConfigureAwait(false);

        var matchupTask = TrySubstrateAsync(() => _substrate.MatchupAsync(trimmedA, trimmedB, ct), ct);
        var fieldTask = TrySubstrateAsync(() => _substrate.ResponseFieldAsync(trimmedA, trimmedB, 256, 12, ct), ct);
        var meshATask = TrySubstrateAsync(() => _substrate.MeshAsync(sideAInfo.IdHex, 32, 32, ct), ct);
        var meshBTask = TrySubstrateAsync(() => _substrate.MeshAsync(sideBInfo.IdHex, 32, 32, ct), ct);
        var entityATask = TrySubstrateAsync(() => _substrate.ExploreEntityAsync(sideAInfo.IdHex, 40, 20, ct), ct);
        var entityBTask = TrySubstrateAsync(() => _substrate.ExploreEntityAsync(sideBInfo.IdHex, 40, 20, ct), ct);
        var recordATask = TrySubstrateAsync(() => _substrate.EntityRecordAsync(sideAInfo.IdHex, ct), ct);
        var recordBTask = TrySubstrateAsync(() => _substrate.EntityRecordAsync(sideBInfo.IdHex, ct), ct);

        await Task.WhenAll(
            matchupTask, fieldTask, meshATask, meshBTask,
            entityATask, entityBTask, recordATask, recordBTask).ConfigureAwait(false);

        var matchup = matchupTask.Result;
        var field = fieldTask.Result;
        var meshA = meshATask.Result;
        var meshB = meshBTask.Result;
        var entityA = entityATask.Result;
        var entityB = entityBTask.Result;
        var recordA = matchup?.X.Record ?? recordATask.Result;
        var recordB = matchup?.Y.Record ?? recordBTask.Result;

        var coordA = SelectCoord(sideAInfo.Coord, entityA);
        var coordB = SelectCoord(sideBInfo.Coord, entityB);
        var midpoint = ComputeMidpoint4d(coordA, coordB);
        double midpointRadius = Norm4d(midpoint);
        double distance4d = Distance4d(coordA, coordB);

        var novelMerkleId = ComposeMerklePair(sideAInfo.Hash, sideBInfo.Hash).ToHex();

        string labelA = BestLabel(sideAInfo.Label, matchup?.X.Label, entityA?.Label, meshA?.Label, sideAInfo.IdHex);
        string labelB = BestLabel(sideBInfo.Label, matchup?.Y.Label, entityB?.Label, meshB?.Label, sideBInfo.IdHex);

        bool witnessedA = entityA?.Exists == true
            || (meshA is not null && (meshA.BelongsTo.Count > 0 || meshA.Roster.Count > 0))
            || (recordA is not null && (recordA.Confirmed + recordA.Contested + recordA.Refuted + recordA.Thin) > 0);
        bool witnessedB = entityB?.Exists == true
            || (meshB is not null && (meshB.BelongsTo.Count > 0 || meshB.Roster.Count > 0))
            || (recordB is not null && (recordB.Confirmed + recordB.Contested + recordB.Refuted + recordB.Thin) > 0);

        var bridges = ExtractBridges(
            sideAInfo.IdHex, labelA,
            sideBInfo.IdHex, labelB,
            meshA, meshB, field, matchup);

        var sharedTape = (matchup?.Tape ?? Array.Empty<TapeRow>())
            .Where(static t => string.Equals(t.Holder, "both", StringComparison.OrdinalIgnoreCase))
            .Take(24)
            .ToArray();

        string? synthesisSummary = null;
        string? synthesisFirmware = null;
        IReadOnlyList<EngineWitnessShare>? turnShares = null;

        if (_turns.Unavailable is null)
        {
            var synthPrompt = $"{labelA} {labelB}";

            try
            {
                var turnReq = new EngineTurnRequest(
                    FirmwarePath: null,
                    ModelName: "constructive",
                    Prompt: synthPrompt,
                    Messages: null,
                    SystemPrompt: null,
                    User: "arena-combine",
                    Session: $"arena-combine-{sideAInfo.IdHex[..8]}-{sideBInfo.IdHex[..8]}",
                    ReadOnly: true,
                    MaxTokens: 160,
                    Temperature: 0.0,
                    StopSequences: null,
                    Seed: 0,
                    Authority: new EngineAuthorityScope(
                        Scoped: false,
                        Capabilities: (uint)LaplaceNative.LP_CAP_READ,
                        AllowWrite: false),
                    Envelope: null);

                var receipt = await _turns.TurnAsync(turnReq, "fast", 150_000, null, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(receipt.Response))
                {
                    synthesisSummary = receipt.Response.Trim();
                    synthesisFirmware = "constructive";
                }
                if (receipt.AbiResult?.Shares is { Count: > 0 } abiShares)
                    turnShares = abiShares;
            }
            catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException)
            {
                // Synthesis enrichment is optional when native turn execution is unavailable.
            }
        }

        IReadOnlyDictionary<string, string>? shareLabels = null;
        if (turnShares is { Count: > 0 })
        {
            var wids = turnShares.Where(static s => s.Witness != Hash128.Zero).Select(static s => s.Witness.ToHex()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (wids.Length > 0)
                shareLabels = await _substrate.ResolveWitnessLabelsAsync(wids, ct).ConfigureAwait(false);
        }

        var shares = BuildCombineShares(turnShares, shareLabels, entityA, entityB, bridges, matchup);
        int sharesTotalBp = shares.Sum(static s => s.ShareBp);

        var summaryA = new ArenaEntitySummary(
            IdHex: sideAInfo.IdHex,
            Label: labelA,
            Tier: entityA?.Tier ?? sideAInfo.Tier,
            HubType: entityA?.Type ?? meshA?.HubType,
            Witnessed: witnessedA,
            Coord: coordA,
            Record: recordA,
            Nodes: sideAInfo.Nodes);

        var summaryB = new ArenaEntitySummary(
            IdHex: sideBInfo.IdHex,
            Label: labelB,
            Tier: entityB?.Tier ?? sideBInfo.Tier,
            HubType: entityB?.Type ?? meshB?.HubType,
            Witnessed: witnessedB,
            Coord: coordB,
            Record: recordB,
            Nodes: sideBInfo.Nodes);

        return new ArenaCombineResponse(
            Object: "laplace.arena.combine",
            SideA: summaryA,
            SideB: summaryB,
            NovelMerkleId: novelMerkleId,
            Midpoint4d: midpoint,
            MidpointRadius: midpointRadius,
            Distance4d: distance4d,
            Bridges: bridges,
            SharedTape: sharedTape,
            SynthesisSummary: synthesisSummary,
            SynthesisFirmware: synthesisFirmware,
            Shares: shares,
            SharesTotalBp: sharesTotalBp);
    }

    public async Task<ArenaHighwayStepResponse> HighwayStepAsync(
        string currentId, string nextId, string targetId, int stepCount, CancellationToken ct)
    {
        if (!Hash128.TryParseHex(currentId?.Trim(), out var currentHash))
            throw new ArgumentException("Field 'current_id' must be a 32-hex entity id.", nameof(currentId));
        if (!Hash128.TryParseHex(nextId?.Trim(), out var nextHash))
            throw new ArgumentException("Field 'next_id' must be a 32-hex entity id.", nameof(nextId));
        if (!Hash128.TryParseHex(targetId?.Trim(), out var targetHash))
            throw new ArgumentException("Field 'target_id' must be a 32-hex entity id.", nameof(targetId));

        string currentHex = currentHash.ToHex();
        string nextHex = nextHash.ToHex();
        string targetHex = targetHash.ToHex();
        int safeSteps = Math.Max(0, stepCount);

        var currentMesh = await _substrate.MeshAsync(currentHex, 80, 80, ct).ConfigureAwait(false);
        var currentNeighbors = CombineMeshLinks(currentMesh);

        bool isNeighbor = !string.Equals(currentHex, nextHex, StringComparison.OrdinalIgnoreCase)
            && currentNeighbors.Any(link => string.Equals(link.Id, nextHex, StringComparison.OrdinalIgnoreCase));

        if (!isNeighbor)
        {
            string msg = string.Equals(currentHex, nextHex, StringComparison.OrdinalIgnoreCase)
                ? "Hop target must differ from the current entity."
                : $"Entity '{nextHex}' is not an attested neighbor or member in '{currentHex}'s mesh.";

            return new ArenaHighwayStepResponse(
                Object: "laplace.arena.highway_step",
                Valid: false,
                Message: msg,
                CurrentId: currentHex,
                NextId: nextHex,
                TargetId: targetHex,
                StepCount: safeSteps,
                ReachedTarget: false,
                NextEntity: null,
                TargetRecord: null,
                Shares: Array.Empty<ArenaWitnessShareView>(),
                SharesTotalBp: 0,
                Error: new ErrorBody("invalid_request_error", "invalid_highway_hop", msg));
        }

        var nextMesh = await _substrate.MeshAsync(nextHex, 80, 80, ct).ConfigureAwait(false);
        var nextNeighbors = CombineMeshLinks(nextMesh);
        var nextEntityRef = new ArenaEntityRef(
            Id: nextHex,
            Label: BestLabel(nextMesh?.Label, nextHex),
            HubType: nextMesh?.HubType,
            Neighbors: nextNeighbors);

        bool reachedTarget = string.Equals(nextHex, targetHex, StringComparison.OrdinalIgnoreCase);
        EntityRecordResponse? targetRecord = null;
        IReadOnlyList<ArenaWitnessShareView> shares = Array.Empty<ArenaWitnessShareView>();

        if (reachedTarget)
        {
            var recordTask = TrySubstrateAsync(() => _substrate.EntityRecordAsync(targetHex, ct), ct);
            var entityTask = TrySubstrateAsync(() => _substrate.ExploreEntityAsync(targetHex, 30, 30, ct), ct);
            await Task.WhenAll(recordTask, entityTask).ConfigureAwait(false);

            targetRecord = recordTask.Result;
            shares = BuildEntityShares(entityTask.Result, nextNeighbors);
        }

        return new ArenaHighwayStepResponse(
            Object: "laplace.arena.highway_step",
            Valid: true,
            Message: reachedTarget ? "Target entity reached via attested highway hops." : "Valid hop recorded.",
            CurrentId: currentHex,
            NextId: nextHex,
            TargetId: targetHex,
            StepCount: safeSteps + 1,
            ReachedTarget: reachedTarget,
            NextEntity: nextEntityRef,
            TargetRecord: targetRecord,
            Shares: shares,
            SharesTotalBp: shares.Sum(static s => s.ShareBp));
    }

    public async Task<ArenaBlindMatchupResponse> BlindMatchupAsync(
        string prompt,
        string firmwareA,
        string firmwareB,
        EngineAuthorityScope authority,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Field 'prompt' is required.", nameof(prompt));

        string normA = NormalizeFirmware(firmwareA, nameof(firmwareA));
        string normB = NormalizeFirmware(firmwareB, nameof(firmwareB));

        if (_turns.Unavailable is { } why)
            throw new SubstrateUnavailableException("Native engine turns are unavailable: " + why);

        var safeScope = authority ?? new EngineAuthorityScope(
            Witnesses: null,
            Scoped: false,
            Capabilities: (uint)LaplaceNative.LP_CAP_READ,
            Disposition: (int)LaplaceNative.LP_DISPOSE_ALLOW,
            MinTrust: 0.0,
            AllowWrite: false);

        string trimmedPrompt = prompt.Trim();

        NativeTurnReceipt receiptA = await ExecuteReadOnlyTurnAsync(normA, trimmedPrompt, safeScope, ct).ConfigureAwait(false);
        NativeTurnReceipt receiptB = await ExecuteReadOnlyTurnAsync(normB, trimmedPrompt, safeScope, ct).ConfigureAwait(false);

        var blindWitnessIds = (receiptA.AbiResult?.Shares ?? Array.Empty<EngineWitnessShare>())
            .Concat(receiptB.AbiResult?.Shares ?? Array.Empty<EngineWitnessShare>())
            .Where(static s => s.Witness != Hash128.Zero)
            .Select(static s => s.Witness.ToHex())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var blindLabels = blindWitnessIds.Length > 0
            ? await _substrate.ResolveWitnessLabelsAsync(blindWitnessIds, ct).ConfigureAwait(false)
            : null;

        bool swapped = RandomNumberGenerator.GetInt32(2) == 1;
        var (leftFw, leftReceipt) = swapped ? (normB, receiptB) : (normA, receiptA);
        var (rightFw, rightReceipt) = swapped ? (normA, receiptA) : (normB, receiptB);

        return new ArenaBlindMatchupResponse(
            Object: "laplace.arena.blind_matchup",
            Prompt: trimmedPrompt,
            Left: ToBlindSlot("left", leftReceipt),
            Right: ToBlindSlot("right", rightReceipt),
            RevealLeft: ToBlindReveal("left", leftFw, leftReceipt, blindLabels),
            RevealRight: ToBlindReveal("right", rightFw, rightReceipt, blindLabels),
            Swapped: swapped);
    }

    private async Task<NativeTurnReceipt> ExecuteReadOnlyTurnAsync(
        string firmware, string prompt, EngineAuthorityScope authority, CancellationToken ct)
    {
        var req = new EngineTurnRequest(
            FirmwarePath: null,
            ModelName: firmware,
            Prompt: prompt,
            Messages: null,
            SystemPrompt: null,
            User: "arena-matchup",
            Session: $"arena-blind-{Guid.NewGuid():N}",
            ReadOnly: true,
            MaxTokens: 256,
            Temperature: 0.0,
            StopSequences: null,
            Seed: 0L,
            Authority: authority,
            Envelope: null);

        try
        {
            return await _turns.TurnAsync(req, "standard", 8_000_000, null, ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            throw new SubstrateUnavailableException($"Blind matchup turn failed for firmware '{firmware}': {ex.Message}", ex);
        }
    }

    private static ArenaBlindSlotView ToBlindSlot(string slot, NativeTurnReceipt receipt)
    {
        var abi = receipt.AbiResult;
        return new ArenaBlindSlotView(
            Slot: slot,
            Response: receipt.Response,
            PromptId: receipt.PromptId,
            ResponseId: receipt.ResponseId,
            TopSalience: abi?.TopSalience ?? 0.0,
            MeanConfidence: abi?.MeanConfidence ?? 0.0,
            WallUs: abi?.Work.wall_us ?? 0UL,
            DbProbes: abi?.Work.db_probes ?? 0UL,
            TokensOut: abi?.Work.tokens_out ?? 0u,
            OodaRoundsRun: abi?.OodaRoundsRun ?? 0,
            OodaVerified: abi?.OodaVerified ?? false);
    }

    private static ArenaBlindRevealSide ToBlindReveal(
        string slot,
        string firmware,
        NativeTurnReceipt receipt,
        IReadOnlyDictionary<string, string>? witnessLabels = null)
    {
        var abi = receipt.AbiResult;
        var shares = FromAbiShares(abi?.Shares, witnessLabels);
        return new ArenaBlindRevealSide(
            Slot: slot,
            Firmware: firmware,
            FirmwareId: abi is null || abi.FirmwareId == Hash128.Zero ? null : abi.FirmwareId.ToHex(),
            Disposition: !string.IsNullOrWhiteSpace(receipt.Disposition) ? receipt.Disposition : "accepted",
            Shares: shares,
            SharesTotalBp: shares.Sum(static s => s.ShareBp));
    }

    private static IReadOnlyList<ArenaBridgeHopView> ExtractBridges(
        string idA, string labelA,
        string idB, string labelB,
        MeshResponse? meshA,
        MeshResponse? meshB,
        ResponseFieldResponse? field,
        MatchupResponse? matchup)
    {
        var linksA = new Dictionary<string, MeshLink>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in CombineMeshLinks(meshA))
        {
            if (string.Equals(l.Id, idA, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(l.Id, idB, StringComparison.OrdinalIgnoreCase))
                continue;
            linksA.TryAdd(l.Id, l);
        }

        var linksB = new Dictionary<string, MeshLink>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in CombineMeshLinks(meshB))
        {
            if (string.Equals(l.Id, idA, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(l.Id, idB, StringComparison.OrdinalIgnoreCase))
                continue;
            linksB.TryAdd(l.Id, l);
        }

        var bridges = new Dictionary<string, ArenaBridgeHopView>(StringComparer.OrdinalIgnoreCase);

        // 1. Direct mesh intersection A -> C <- B
        foreach (var (cid, la) in linksA)
        {
            if (!linksB.TryGetValue(cid, out var lb)) continue;
            double mu = ((double)(la.EffMu ?? 0m) + (double)(lb.EffMu ?? 0m)) * 0.5;
            long wits = Math.Max(1L, la.Witnesses + lb.Witnesses);
            bridges[cid] = new ArenaBridgeHopView(
                BridgeId: cid.ToLowerInvariant(),
                BridgeLabel: BestLabel(la.Label, lb.Label, cid),
                RelationA: string.IsNullOrWhiteSpace(la.Relation) ? "mesh" : la.Relation,
                RelationB: string.IsNullOrWhiteSpace(lb.Relation) ? "mesh" : lb.Relation,
                ClaimIdA: null,
                ClaimIdB: null,
                EffMu: mu,
                Witnesses: wits,
                Source: "mesh_intersection");
        }

        // 2. Response-field shared targets and connections
        if (field is not null)
        {
            var sideARows = new Dictionary<string, ResponseFieldEntry>(StringComparer.OrdinalIgnoreCase);
            var sideBRows = new Dictionary<string, ResponseFieldEntry>(StringComparer.OrdinalIgnoreCase);

            foreach (var row in field.Rows)
            {
                if (string.IsNullOrWhiteSpace(row.EntityId)) continue;
                if (string.Equals(row.EntityId, idA, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(row.EntityId, idB, StringComparison.OrdinalIgnoreCase))
                    continue;

                bool fromA = string.Equals(row.AnchorId, idA, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(row.Anchor, labelA, StringComparison.OrdinalIgnoreCase);
                bool fromB = string.Equals(row.AnchorId, idB, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(row.Anchor, labelB, StringComparison.OrdinalIgnoreCase);

                if (fromA) sideARows.TryAdd(row.EntityId, row);
                if (fromB) sideBRows.TryAdd(row.EntityId, row);
            }

            foreach (var (cid, ra) in sideARows)
            {
                if (!sideBRows.TryGetValue(cid, out var rb)) continue;
                double muA = (ra.Rating ?? 0.0) - 2.0 * (ra.Deviation ?? 0.0);
                double muB = (rb.Rating ?? 0.0) - 2.0 * (rb.Deviation ?? 0.0);
                double mu = (muA + muB) * 0.5;
                long wits = Math.Max(1L, (ra.Witnesses ?? 0L) + (rb.Witnesses ?? 0L));

                if (!bridges.TryGetValue(cid, out var existing) || mu > existing.EffMu)
                {
                    bridges[cid] = new ArenaBridgeHopView(
                        BridgeId: cid.ToLowerInvariant(),
                        BridgeLabel: BestLabel(ra.Label, rb.Label, cid),
                        RelationA: ra.Relation ?? ra.Route,
                        RelationB: rb.Relation ?? rb.Route,
                        ClaimIdA: ra.ClaimId,
                        ClaimIdB: rb.ClaimId,
                        EffMu: mu,
                        Witnesses: wits,
                        Source: "response_field");
                }
            }

            if (field.Connections is { Count: > 0 } conns)
            {
                foreach (var conn in conns)
                {
                    string? candidateId = conn.ToId ?? conn.FromId;
                    string candidateLabel = conn.ToId is not null ? conn.To : conn.From;
                    if (string.IsNullOrWhiteSpace(candidateId) || !Hash128.TryParseHex(candidateId, out _))
                        continue;
                    if (string.Equals(candidateId, idA, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(candidateId, idB, StringComparison.OrdinalIgnoreCase))
                        continue;
                    bridges.TryAdd(candidateId, new ArenaBridgeHopView(
                        BridgeId: candidateId.ToLowerInvariant(),
                        BridgeLabel: BestLabel(candidateLabel, candidateId),
                        RelationA: conn.Relation,
                        RelationB: conn.Relation,
                        ClaimIdA: conn.ClaimId,
                        ClaimIdB: conn.ClaimId,
                        EffMu: 1500.0,
                        Witnesses: Math.Max(1L, conn.Witnesses ?? 1L),
                        Source: "lexicon_connection"));
                }
            }
        }

        // 3. Matchup shared readings when both sides share a definition synset
        if (matchup?.X.Readings is { Count: > 0 } rx && matchup.Y.Readings is { Count: > 0 } ry)
        {
            var yDefs = ry.ToDictionary(static r => r.DefinitionId, StringComparer.OrdinalIgnoreCase);
            foreach (var rA in rx)
            {
                if (!yDefs.TryGetValue(rA.DefinitionId, out var rB)) continue;
                if (!Hash128.TryParseHex(rA.DefinitionId, out _)) continue;
                double mu = ((double)rA.EffMu + (double)rB.EffMu) * 0.5;
                bridges.TryAdd(rA.DefinitionId, new ArenaBridgeHopView(
                    BridgeId: rA.DefinitionId.ToLowerInvariant(),
                    BridgeLabel: BestLabel(rA.Definition, rB.Definition, rA.DefinitionId),
                    RelationA: "sense",
                    RelationB: "sense",
                    ClaimIdA: rA.Paths.FirstOrDefault()?.FirstOrDefault()?.ClaimId,
                    ClaimIdB: rB.Paths.FirstOrDefault()?.FirstOrDefault()?.ClaimId,
                    EffMu: mu,
                    Witnesses: Math.Max(1L, rA.Witnesses + rB.Witnesses),
                    Source: "matchup_reading"));
            }
        }

        return bridges.Values
            .OrderByDescending(static b => b.EffMu)
            .ThenByDescending(static b => b.Witnesses)
            .ThenBy(static b => b.BridgeId, StringComparer.Ordinal)
            .Take(24)
            .ToArray();
    }
}
