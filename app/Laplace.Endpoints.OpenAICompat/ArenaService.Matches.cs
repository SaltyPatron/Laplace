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

        if (_turns.Unavailable is { } unavailable) throw new SubstrateUnavailableException(unavailable);
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<NativeTurnReceipt>? synthesis = null;

        // Both labels are fixed before starting the independent, read-only
        // turn. Release the projection lane before awaiting the turn lane.
        var (sideAInfo, sideBInfo, matchup, bridges, meshA, meshB, entityA, entityB, recordA, recordB,
            labelA, labelB, attributed, shareLabels) = _substrate.ReadSnapshot(view =>
        {
            var left = ResolveSide(view, a, ct);
            var right = ResolveSide(view, b, ct);
            // BestLabel always prefers an explicit display name. A pair
            // of surface inputs can run immediately. Opaque references need
            // the mesh and label projections first.
            string x = BestLabel(left.Label), y = BestLabel(right.Label);
            if (x.Length != 0 && y.Length != 0 && !LooksLikeHex(x) && !LooksLikeHex(y))
                synthesis = SynthesizeAsync(left, right, x, y, scope.Token);
            try
            {
                var roots = SubstrateClient.ResolvePair(view, [a, b]);
                var leftEntity = SubstrateClient.Header(view, left.Hash);
                var rightEntity = SubstrateClient.Header(view, right.Hash);
                var leftMesh = SubstrateClient.Mesh(view, left.IdHex, 32, 32);
                var rightMesh = SubstrateClient.Mesh(view, right.IdHex, 32, 32);
                if (synthesis is null)
                {
                    bool paired = roots[0].HasValue && roots[1].HasValue;
                    x = BestLabel(left.Label, paired ? roots[0]?.Label : null, leftEntity.Label, leftMesh?.Label, left.IdHex);
                    y = BestLabel(right.Label, paired ? roots[1]?.Label : null, rightEntity.Label, rightMesh?.Label, right.IdHex);
                    synthesis = SynthesizeAsync(left, right, x, y, scope.Token);
                }
                var cards = SubstrateClient.Matchup(view, roots, includeFacts: false);
                var leftRecord = cards?.X.Record ?? ReadRecord(view, left.IdHex);
                var rightRecord = cards?.Y.Record ?? ReadRecord(view, right.IdHex);
                var comparison = view.SharedTargets([left.Hash, right.Hash], 256, null);
                var links = ExtractBridges(left.IdHex, right.IdHex, leftMesh, rightMesh, comparison, cards);
                // Credit only evidence carried by displayed bridges. When there
                // are no claim-bearing bridges, retain the entity evidence path.
                var proof = links.SelectMany(link => new[] { link.ClaimIdA, link.ClaimIdB })
                    .OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                    .Select(hex => Hash128.ParseHex(hex)).ToArray();
                var attribution = proof.Length > 0 ? view.Attribution(proof) :
                    EntityAttribution(view, ReadEntity(view, left.IdHex, 40, 20), ReadEntity(view, right.IdHex, 40, 20));
                return (left, right, cards, links, leftMesh, rightMesh, leftEntity, rightEntity,
                    leftRecord, rightRecord, x, y, attribution, view.WitnessLabels());
            }
            catch
            {
                scope.Cancel();
                _ = synthesis?.ContinueWith(static failed => _ = failed.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                throw;
            }
        }, ct);
        var receipt = await (synthesis ?? throw new InvalidOperationException("Missing Arena turn.")).ConfigureAwait(false);

        var coordA = SelectCoord(sideAInfo.Coord, entityA);
        var coordB = SelectCoord(sideBInfo.Coord, entityB);
        var midpoint = ComputeMidpoint4d(coordA, coordB);
        double midpointRadius = Norm4d(midpoint);
        double distance4d = Distance4d(coordA, coordB);

        var novelMerkleId = ComposeMerklePair(sideAInfo.Hash, sideBInfo.Hash).ToHex();

        bool witnessedA = entityA?.Exists == true
            || (meshA is not null && (meshA.BelongsTo.Count > 0 || meshA.Roster.Count > 0))
            || (recordA is not null && (recordA.Confirmed + recordA.Contested + recordA.Refuted + recordA.Thin) > 0);
        bool witnessedB = entityB?.Exists == true
            || (meshB is not null && (meshB.BelongsTo.Count > 0 || meshB.Roster.Count > 0))
            || (recordB is not null && (recordB.Confirmed + recordB.Contested + recordB.Refuted + recordB.Thin) > 0);

        var sharedTape = (matchup?.Tape ?? Array.Empty<TapeRow>())
            .Where(static t => string.Equals(t.Holder, "both", StringComparison.OrdinalIgnoreCase))
            .Take(24)
            .ToArray();

        string? synthesisSummary = null;
        string? synthesisFirmware = null;
        IReadOnlyList<EngineWitnessShare>? turnShares = null;

        if (!string.IsNullOrWhiteSpace(receipt.Response))
        {
            synthesisSummary = receipt.Response.Trim();
            synthesisFirmware = "constructive";
        }
        if (receipt.AbiResult?.Shares is { Count: > 0 } abiShares)
            turnShares = abiShares;

        var shares = FromAbiShares(turnShares is { Count: > 0 } ? turnShares : attributed, shareLabels);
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

    private Task<NativeTurnReceipt> SynthesizeAsync(ResolvedSide sideAInfo, ResolvedSide sideBInfo,
        string labelA, string labelB, CancellationToken ct)
    {
        var synthPrompt = $"{labelA} {labelB}";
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
        return _turns.TurnAsync(turnReq, "fast", 150_000, null, ct);
    }

    public Task<ArenaHighwayStepResponse> HighwayStepAsync(
        string currentId, string nextId, string targetId, int stepCount, CancellationToken ct) =>
        Task.FromResult(_substrate.ReadSnapshot(view => HighwayStep(view, currentId, nextId, targetId, stepCount), ct));

    private static ArenaHighwayStepResponse HighwayStep(LaplaceEngineAbi.EntitySnapshot view,
        string currentId, string nextId, string targetId, int stepCount)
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

        var currentMesh = SubstrateClient.Mesh(view, currentHex, 80, 80);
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

        var nextMesh = SubstrateClient.Mesh(view, nextHex, 80, 80);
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
            targetRecord = ReadRecord(view, targetHex);
            shares = BuildEntityShares(view, ReadEntity(view, targetHex, 30, 30));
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
        string idA, string idB,
        MeshResponse? meshA,
        MeshResponse? meshB,
        IReadOnlyList<FieldEvidence> field,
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
            long wits = la.Witnesses + lb.Witnesses;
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

        // Each returned common target carries the original strand on
        // each side. Only the caller's two IDs identify those sides.
        var sideARows = new Dictionary<string, FieldEvidence>(StringComparer.Ordinal);
        var sideBRows = new Dictionary<string, FieldEvidence>(StringComparer.Ordinal);
        foreach (var row in field)
        {
            if (row.Source is null || row.Claim is null || row.Route != 0 || row.Relation is null)
                throw new InvalidDataException("Shared target has no direct strand.");
            if (row.Witnesses is not > 0) continue;
            string target = Convert.ToHexStringLower(row.Target);
            if (target == idA || target == idB) continue;
            string source = Convert.ToHexStringLower(row.Source);
            if (source == idA) sideARows.TryAdd(target, row);
            if (source == idB) sideBRows.TryAdd(target, row);
        }

        static string Relation(FieldEvidence row) => row.Source.AsSpan().SequenceEqual(row.Relation)
            ? "member" : row.RelationLabel ?? throw new InvalidDataException("Missing strand relation label.");
        foreach (var (cid, ra) in sideARows)
        {
            if (!sideBRows.TryGetValue(cid, out var rb)) continue;
            double muA = (ra.Rating ?? 0.0) - 2.0 * (ra.Deviation ?? 0.0);
            double muB = (rb.Rating ?? 0.0) - 2.0 * (rb.Deviation ?? 0.0);
            double mu = (muA + muB) * 0.5;
            long wits = ra.Witnesses.GetValueOrDefault() + rb.Witnesses.GetValueOrDefault();
            if (!bridges.TryGetValue(cid, out var existing) || mu > existing.EffMu)
            {
                bridges[cid] = new ArenaBridgeHopView(
                    BridgeId: cid, BridgeLabel: BestLabel(ra.TargetLabel, rb.TargetLabel, cid),
                    RelationA: Relation(ra), RelationB: Relation(rb),
                    ClaimIdA: Convert.ToHexStringLower(ra.Claim!), ClaimIdB: Convert.ToHexStringLower(rb.Claim!),
                    EffMu: mu, Witnesses: wits, Source: "response_field");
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
                    Witnesses: rA.Witnesses + rB.Witnesses,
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
