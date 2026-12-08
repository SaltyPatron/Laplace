using Laplace.Api.Contracts;
using Laplace.Engine.Core;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed partial class ArenaService
{
    private sealed record DetectiveSelection(
        CandidateEntity ClaimEntity,
        string ClaimSummary,
        EntityRecordResponse? Record,
        RawWitnessSource TrueWitness,
        IReadOnlyList<ArenaWitnessCandidate> Candidates,
        IReadOnlyList<RawWitnessSource> AllWitnesses);

    private sealed record HighwaySelection(
        CandidateEntity Start,
        MeshResponse? StartMesh,
        IReadOnlyList<MeshLink> StartNeighbors,
        CandidateEntity Target,
        string? TargetHubType,
        int? HintHops);

    public async Task<ArenaChallengeResponse> GetChallengeAsync(string? mode, string? seed, CancellationToken ct)
    {
        string normalizedMode = NormalizeMode(mode);
        string normalizedSeed = NormalizeSeed(seed);
        string token = ComputeChallengeToken(normalizedMode, normalizedSeed);

        var pool = await LoadCandidatePoolAsync(ct).ConfigureAwait(false);
        if (pool.Count == 0)
            throw new SubstrateUnavailableException("No substrate entities are available for an Arena challenge.");

        switch (normalizedMode)
        {
            case "highway_race":
                return await BuildHighwayChallengeAsync(normalizedSeed, token, pool, ct).ConfigureAwait(false);
            case "graphle":
                return await BuildGraphleChallengeAsync(normalizedSeed, token, pool, ct).ConfigureAwait(false);
            case "provenance_detective":
                return await BuildProvenanceDetectiveChallengeAsync(normalizedSeed, token, pool, ct).ConfigureAwait(false);
            default:
                throw new ArgumentException($"Unsupported arena challenge mode '{mode}'.", nameof(mode));
        }
    }

    public async Task<ArenaVerifyResponse> VerifyChallengeAsync(
        string mode, string? seed, string guess, CancellationToken ct, bool reveal = false)
    {
        string normalizedMode = NormalizeMode(mode);
        string normalizedSeed = NormalizeSeed(seed);
        string trimmedGuess = (guess ?? string.Empty).Trim();

        if (!reveal && string.IsNullOrWhiteSpace(trimmedGuess))
            throw new ArgumentException("Field 'guess' is required unless 'reveal' is true.", nameof(guess));

        var pool = await LoadCandidatePoolAsync(ct).ConfigureAwait(false);
        if (pool.Count == 0)
            throw new SubstrateUnavailableException("No substrate entities are available for challenge verification.");

        if (normalizedMode == "provenance_detective")
        {
            var selection = await SelectDetectiveAsync(normalizedSeed, pool, ct).ConfigureAwait(false);
            bool matched = !string.IsNullOrWhiteSpace(trimmedGuess) && (
                string.Equals(trimmedGuess, selection.TrueWitness.WitnessId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmedGuess, selection.TrueWitness.Label, StringComparison.OrdinalIgnoreCase));

            var shares = NormalizeShares(selection.AllWitnesses);
            bool disclose = matched || reveal;
            return new ArenaVerifyResponse(
                Object: "laplace.arena.verify",
                Mode: normalizedMode,
                Seed: normalizedSeed,
                Correct: matched,
                TargetId: disclose ? selection.TrueWitness.WitnessId : null,
                TargetLabel: disclose ? selection.TrueWitness.Label : null,
                ConsensusRating: selection.TrueWitness.FisherInfo,
                GuessId: Hash128.TryParseHex(trimmedGuess, out var gHex) ? gHex.ToHex() : null,
                Distance4d: null,
                Shares: disclose ? shares : Array.Empty<ArenaWitnessShareView>(),
                SharesTotalBp: disclose ? shares.Sum(static s => s.ShareBp) : 0);
        }

        CandidateEntity target;
        if (normalizedMode == "graphle")
        {
            target = SelectGraphleTarget(normalizedSeed, pool);
        }
        else
        {
            var hw = await SelectHighwayChallengeAsync(normalizedSeed, pool, ct).ConfigureAwait(false);
            target = hw.Target;
        }

        string? guessIdHex = null;
        double[]? guessCoord = null;
        if (!string.IsNullOrWhiteSpace(trimmedGuess))
        {
            if (Hash128.TryParseHex(trimmedGuess, out var parsedGuess))
            {
                guessIdHex = parsedGuess.ToHex();
                var gEnt = await TrySubstrateAsync(() => _substrate.ExploreEntityAsync(guessIdHex, 4, 4, ct), ct).ConfigureAwait(false);
                if (gEnt?.Physicalities is { Count: > 0 } phys)
                    guessCoord = [phys[0].X, phys[0].Y, phys[0].Z, phys[0].M];
            }
            else
            {
                var gSide = await ResolveSideAsync(trimmedGuess, ct).ConfigureAwait(false);
                guessIdHex = gSide.IdHex;
                guessCoord = gSide.Coord;
            }
        }

        bool correct = !string.IsNullOrWhiteSpace(trimmedGuess) && (
            string.Equals(trimmedGuess, target.Label, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmedGuess, target.IdHex, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(guessIdHex, target.IdHex, StringComparison.OrdinalIgnoreCase));

        var targetEntity = await TrySubstrateAsync(() => _substrate.ExploreEntityAsync(target.IdHex, 24, 24, ct), ct).ConfigureAwait(false);
        var targetMesh = await TrySubstrateAsync(() => _substrate.MeshAsync(target.IdHex, 24, 24, ct), ct).ConfigureAwait(false);

        double[] targetCoord = await ResolveTargetCoordAsync(target, targetEntity, ct).ConfigureAwait(false);
        double? distance4d = guessCoord is not null ? Distance4d(guessCoord, targetCoord) : null;

        var entityShares = BuildEntityShares(targetEntity, CombineMeshLinks(targetMesh));
        double rating = ComputeConsensusRating(target, targetEntity);
        bool showAnswer = correct || reveal;

        return new ArenaVerifyResponse(
            Object: "laplace.arena.verify",
            Mode: normalizedMode,
            Seed: normalizedSeed,
            Correct: correct,
            TargetId: showAnswer ? target.IdHex : null,
            TargetLabel: showAnswer ? target.Label : null,
            ConsensusRating: rating,
            GuessId: guessIdHex,
            Distance4d: distance4d,
            Shares: showAnswer ? entityShares : Array.Empty<ArenaWitnessShareView>(),
            SharesTotalBp: showAnswer ? entityShares.Sum(static s => s.ShareBp) : 0);
    }

    private async Task<HighwaySelection> SelectHighwayChallengeAsync(
        string seed, IReadOnlyList<CandidateEntity> pool, CancellationToken ct)
    {
        var start = SelectDeterministic(pool, $"highway_race_start:{seed}");
        var startMesh = await TrySubstrateAsync(() => _substrate.MeshAsync(start.IdHex, 40, 40, ct), ct).ConfigureAwait(false);
        var startNeighbors = CombineMeshLinks(startMesh);

        CandidateEntity? chosenTarget = null;
        string? targetHubType = null;
        int? hintHops = null;

        // Prefer a genuine 2-hop target reachable from start's mesh so the path is navigable.
        var hop1Candidates = startNeighbors
            .Where(l => !string.Equals(l.Id, start.IdHex, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(l => (double)(l.EffMu ?? 0m))
            .ThenBy(l => l.Id, StringComparer.Ordinal)
            .Take(6)
            .ToArray();

        if (hop1Candidates.Length > 0)
        {
            var startNeighborIds = hop1Candidates.Select(l => l.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var hop1Pick = hop1Candidates[(int)(SeedHashU64($"highway_hop1:{seed}") % (ulong)hop1Candidates.Length)];
            var hop1Mesh = await TrySubstrateAsync(() => _substrate.MeshAsync(hop1Pick.Id, 40, 40, ct), ct).ConfigureAwait(false);
            var hop2Links = CombineMeshLinks(hop1Mesh)
                .Where(l => !string.Equals(l.Id, start.IdHex, StringComparison.OrdinalIgnoreCase)
                         && !string.Equals(l.Id, hop1Pick.Id, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            var twoHopOnly = hop2Links
                .Where(l => !startNeighborIds.Contains(l.Id))
                .ToArray();
            var pickedHop2 = twoHopOnly.Length > 0
                ? twoHopOnly[(int)(SeedHashU64($"highway_hop2:{seed}") % (ulong)twoHopOnly.Length)]
                : hop2Links.Length > 0
                    ? hop2Links[(int)(SeedHashU64($"highway_hop2:{seed}") % (ulong)hop2Links.Length)]
                    : null;

            if (pickedHop2 is not null)
            {
                chosenTarget = new CandidateEntity(
                    pickedHop2.Id,
                    BestLabel(pickedHop2.Label, pickedHop2.Id),
                    (double)(pickedHop2.EffMu ?? 0m),
                    pickedHop2.Witnesses);
                targetHubType = pickedHop2.HubType;
                hintHops = twoHopOnly.Length > 0 ? 2 : 1;
            }
            else
            {
                chosenTarget = new CandidateEntity(
                    hop1Pick.Id,
                    BestLabel(hop1Pick.Label, hop1Pick.Id),
                    (double)(hop1Pick.EffMu ?? 0m),
                    hop1Pick.Witnesses);
                targetHubType = hop1Pick.HubType;
                hintHops = 1;
            }
        }

        if (chosenTarget is null)
        {
            var others = pool.Where(p => !string.Equals(p.IdHex, start.IdHex, StringComparison.OrdinalIgnoreCase)).ToArray();
            chosenTarget = others.Length > 0
                ? SelectDeterministic(others, $"highway_race_target:{seed}")
                : start;
        }

        return new HighwaySelection(start, startMesh, startNeighbors, chosenTarget, targetHubType, hintHops);
    }

    private async Task<ArenaChallengeResponse> BuildHighwayChallengeAsync(
        string seed, string token, IReadOnlyList<CandidateEntity> pool, CancellationToken ct)
    {
        var hw = await SelectHighwayChallengeAsync(seed, pool, ct).ConfigureAwait(false);

        return new ArenaChallengeResponse(
            Object: "laplace.arena.challenge",
            Mode: "highway_race",
            Seed: seed,
            ChallengeToken: token,
            Instructions: "Navigate from Start (S) to Target (T) by stepping through attested mesh neighbors. Every hop is verified live against the substrate mesh.",
            Start: new ArenaEntityRef(
                Id: hw.Start.IdHex,
                Label: BestLabel(hw.StartMesh?.Label, hw.Start.Label, hw.Start.IdHex),
                HubType: hw.StartMesh?.HubType,
                Neighbors: hw.StartNeighbors),
            Target: new ArenaEntityRef(
                Id: hw.Target.IdHex,
                Label: hw.Target.Label,
                HubType: hw.TargetHubType,
                Neighbors: Array.Empty<MeshLink>()),
            OptimalHintHops: hw.HintHops);
    }

    private async Task<ArenaChallengeResponse> BuildGraphleChallengeAsync(
        string seed, string token, IReadOnlyList<CandidateEntity> pool, CancellationToken ct)
    {
        var target = SelectGraphleTarget(seed, pool);
        var entityTask = TrySubstrateAsync(() => _substrate.ExploreEntityAsync(target.IdHex, 24, 16, ct), ct);
        var meshTask = TrySubstrateAsync(() => _substrate.MeshAsync(target.IdHex, 24, 24, ct), ct);
        var recordTask = TrySubstrateAsync(() => _substrate.EntityRecordAsync(target.IdHex, ct), ct);
        await Task.WhenAll(entityTask, meshTask, recordTask).ConfigureAwait(false);

        var entity = entityTask.Result;
        var mesh = meshTask.Result;
        var record = recordTask.Result;

        double[] coord = await ResolveTargetCoordAsync(target, entity, ct).ConfigureAwait(false);
        double radius = Norm4d(coord);
        string quadrant = FormatQuadrant(coord);

        short? tier = entity?.Tier;
        if (tier is null && !LooksLikeHex(target.Label))
        {
            try
            {
                var dec = _decompose.Decompose(target.Label);
                if (dec.Nodes.Count > 0)
                    tier = dec.Nodes.Max(static n => n.Tier);
            }
            catch (InvalidOperationException)
            {
                // Perfcache unavailable; tier remains null.
            }
        }

        var (maskU64, highwayBanks) = InspectHighwayMask(target.IdHex, entity, mesh);

        var redactedNeighbors = new List<ArenaGraphleRedactedNeighbor>();
        foreach (var link in CombineMeshLinks(mesh).Take(8))
        {
            // Never expose a neighbor whose label equals or directly gives away the raw target hex/label.
            string safeLabel = RedactText(link.Label, target.Label, target.IdHex);
            string safeRel = RedactText(link.Relation, target.Label, target.IdHex);
            redactedNeighbors.Add(new ArenaGraphleRedactedNeighbor(
                Relation: safeRel,
                RedactedLabel: safeLabel,
                EffMu: link.EffMu,
                Witnesses: link.Witnesses));
        }

        string redactedPattern = string.Join(' ', target.Label
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string('•', w.Length)));

        // Intentionally omit target ID and target label from the initial payload.
        return new ArenaChallengeResponse(
            Object: "laplace.arena.challenge",
            Mode: "graphle",
            Seed: seed,
            ChallengeToken: token,
            Instructions: "Deduce the hidden substrate entity from its tier, 64-bit highway mask, 4D quadrant coordinates, and redacted mesh neighborhood. Verification happens server-side.",
            Graphle: new ArenaGraphleClues(
                Tier: tier,
                MaskU64: maskU64,
                MaskHex: $"0x{maskU64:x16}",
                HighwayBanks: highwayBanks,
                Quadrant: quadrant,
                Coord: coord,
                Radius: radius,
                LabelLength: target.Label.Length,
                RedactedPattern: string.IsNullOrEmpty(redactedPattern) ? "••••" : redactedPattern,
                HubType: entity?.Type ?? mesh?.HubType,
                Confirmed: record?.Confirmed ?? 0,
                Contested: record?.Contested ?? 0,
                Refuted: record?.Refuted ?? 0,
                Thin: record?.Thin ?? 0,
                RedactedNeighbors: redactedNeighbors));
    }

    private async Task<ArenaChallengeResponse> BuildProvenanceDetectiveChallengeAsync(
        string seed, string token, IReadOnlyList<CandidateEntity> pool, CancellationToken ct)
    {
        var selection = await SelectDetectiveAsync(seed, pool, ct).ConfigureAwait(false);
        return new ArenaChallengeResponse(
            Object: "laplace.arena.challenge",
            Mode: "provenance_detective",
            Seed: seed,
            ChallengeToken: token,
            Instructions: "Inspect the attested claim and choose the true highest-standing witness from the candidate sources below.",
            Detective: new ArenaProvenanceDetectiveClue(
                ClaimEntityId: selection.ClaimEntity.IdHex,
                ClaimEntityLabel: selection.ClaimEntity.Label,
                ClaimSummary: selection.ClaimSummary,
                Record: selection.Record,
                Candidates: selection.Candidates));
    }

    private async Task<DetectiveSelection> SelectDetectiveAsync(
        string seed, IReadOnlyList<CandidateEntity> pool, CancellationToken ct)
    {
        var claimEntity = SelectDeterministic(pool, $"provenance_detective_claim:{seed}");
        var entityTask = TrySubstrateAsync(() => _substrate.ExploreEntityAsync(claimEntity.IdHex, 30, 30, ct), ct);
        var meshTask = TrySubstrateAsync(() => _substrate.MeshAsync(claimEntity.IdHex, 30, 30, ct), ct);
        var recordTask = TrySubstrateAsync(() => _substrate.EntityRecordAsync(claimEntity.IdHex, ct), ct);
        var catalogTask = TrySubstrateAsync(() => _substrate.ExploreCatalogAsync(ct), ct);
        await Task.WhenAll(entityTask, meshTask, recordTask, catalogTask).ConfigureAwait(false);

        var entity = entityTask.Result;
        var mesh = meshTask.Result;
        var record = recordTask.Result;
        var catalog = catalogTask.Result;

        var realWitnesses = ExtractEntityWitnessSources(entity, CombineMeshLinks(mesh));
        if (realWitnesses.Count == 0)
        {
            realWitnesses.Add(new RawWitnessSource(
                WitnessId: claimEntity.IdHex,
                Label: claimEntity.Label,
                Trust: 0.75,
                FisherInfo: claimEntity.Standing > 0 ? claimEntity.Standing : 1500.0,
                Games: (ulong)Math.Max(1L, claimEntity.Witnesses),
                Weight: Math.Max(1.0, claimEntity.Witnesses * 0.75)));
        }

        var orderedReal = realWitnesses
            .OrderByDescending(static w => w.FisherInfo * Math.Max(0.1, w.Trust))
            .ThenByDescending(static w => w.Games)
            .ThenBy(static w => w.WitnessId, StringComparer.Ordinal)
            .ToArray();

        var trueWitness = orderedReal[0];
        var candidatePool = new List<ArenaWitnessCandidate>
        {
            new(trueWitness.WitnessId, trueWitness.Label, "witness"),
        };
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { trueWitness.WitnessId };
        var usedLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { trueWitness.Label };

        if (catalog?.Sources is { Count: > 0 } catSources)
        {
            foreach (var src in catSources.OrderBy(static s => s.Key, StringComparer.Ordinal))
            {
                if (candidatePool.Count >= 4) break;
                string sid = !string.IsNullOrWhiteSpace(src.IdHex) && Hash128.TryParseHex(src.IdHex, out _)
                    ? src.IdHex.ToLowerInvariant()
                    : DeterministicLabelIdHex(src.Key);
                if (usedIds.Contains(sid) || usedLabels.Contains(src.Key)) continue;
                usedIds.Add(sid);
                usedLabels.Add(src.Key);
                candidatePool.Add(new ArenaWitnessCandidate(sid, src.Key, "source"));
            }
        }

        foreach (var peer in orderedReal.Skip(1))
        {
            if (candidatePool.Count >= 4) break;
            if (usedIds.Contains(peer.WitnessId) || usedLabels.Contains(peer.Label)) continue;
            usedIds.Add(peer.WitnessId);
            usedLabels.Add(peer.Label);
            candidatePool.Add(new ArenaWitnessCandidate(peer.WitnessId, peer.Label, "neighbor_witness"));
        }

        foreach (var other in pool)
        {
            if (candidatePool.Count >= 4) break;
            if (string.Equals(other.IdHex, claimEntity.IdHex, StringComparison.OrdinalIgnoreCase)) continue;
            if (usedIds.Contains(other.IdHex) || usedLabels.Contains(other.Label)) continue;
            usedIds.Add(other.IdHex);
            usedLabels.Add(other.Label);
            candidatePool.Add(new ArenaWitnessCandidate(other.IdHex, other.Label, "distractor"));
        }

        // Deterministic seeded shuffle of candidates so the winner position is unpredictable.
        var shuffled = candidatePool
            .OrderBy(c => SeedHashU64($"detective_order:{seed}:{c.WitnessId}"))
            .ThenBy(c => c.WitnessId, StringComparer.Ordinal)
            .ToArray();

        string claimSummary = BuildClaimSummary(claimEntity, entity, mesh);
        return new DetectiveSelection(claimEntity, claimSummary, record, trueWitness, shuffled, orderedReal);
    }

    private static string BuildClaimSummary(
        CandidateEntity claimEntity, ExploreEntityResponse? entity, MeshResponse? mesh)
    {
        if (entity?.SalientFacts is { Count: > 0 } facts)
        {
            var top = facts[0];
            return $"{claimEntity.Label} —[{top.Type}]→ {top.Fact} (μ {top.EffMu:F2}, {top.Witnesses}g)";
        }
        if (entity?.ConsensusOut is { Count: > 0 } outLinks)
        {
            var top = outLinks[0];
            return $"{claimEntity.Label} —[{top.Type}]→ {top.EntityLabel} (μ {top.EffMu:F2}, {top.Witnesses}g)";
        }
        if (mesh?.BelongsTo is { Count: > 0 } up)
        {
            var top = up[0];
            return $"{claimEntity.Label} —[{top.Relation}]→ {top.Label}";
        }
        return $"Attested substrate entity {claimEntity.Label} ({claimEntity.IdHex})";
    }

    private static IReadOnlyList<ArenaWitnessShareView> BuildCombineShares(
        IReadOnlyList<EngineWitnessShare>? turnShares,
        IReadOnlyDictionary<string, string>? shareLabels,
        ExploreEntityResponse? entityA,
        ExploreEntityResponse? entityB,
        IReadOnlyList<ArenaBridgeHopView> bridges,
        MatchupResponse? matchup)
    {
        _ = bridges;
        _ = matchup;
        if (turnShares is { Count: > 0 })
        {
            var abiNormalized = FromAbiShares(turnShares, shareLabels);
            if (abiNormalized.Count > 0)
                return abiNormalized;
        }

        var raw = new List<RawWitnessSource>();
        raw.AddRange(ExtractEntityWitnessSources(entityA, Array.Empty<MeshLink>()));
        raw.AddRange(ExtractEntityWitnessSources(entityB, Array.Empty<MeshLink>()));

        // Only real witness trunks (turn attribution or attested source trunks on entityA/entityB)
        // participate in Fisher share_bp; bridge targets (ADJ, GB, US) and claim edges are content, never witnesses.
        return NormalizeShares(raw);
    }

    private static IReadOnlyList<ArenaWitnessShareView> BuildEntityShares(
        ExploreEntityResponse? entity,
        IReadOnlyList<MeshLink> links)
    {
        var raw = ExtractEntityWitnessSources(entity, links);
        return NormalizeShares(raw);
    }

    private static List<RawWitnessSource> ExtractEntityWitnessSources(
        ExploreEntityResponse? entity,
        IReadOnlyList<MeshLink> links)
    {
        _ = links;
        var raw = new List<RawWitnessSource>();
        if (entity?.Evidence is { Count: > 0 } evidence)
        {
            foreach (var item in evidence)
            {
                if (string.IsNullOrWhiteSpace(item.SourceId) || !Hash128.TryParseHex(item.SourceId, out _))
                    continue;
                string srcId = item.SourceId.ToLowerInvariant();
                string srcLabel = !string.IsNullOrWhiteSpace(item.SourceLabel)
                    ? item.SourceLabel.Trim()
                    : srcId;

                double trust = item.Trust is { } t && double.IsFinite(t) ? Math.Clamp(t, 0.05, 1.0) : 0.6;
                double fisher = item.EffMu > 0 ? (double)item.EffMu : 0.1;
                ulong games = (ulong)Math.Max(1.0, item.Games ?? (double)(item.WitnessCount ?? 1L));
                raw.Add(new RawWitnessSource(
                    WitnessId: srcId,
                    Label: srcLabel,
                    Trust: trust,
                    FisherInfo: fisher,
                    Games: games,
                    Weight: Math.Max(1e-6, fisher * trust * Math.Log2(games + 2.0))));
            }
        }

        static void AddSpiders(List<RawWitnessSource> dst, IReadOnlyList<ExploreSpiderRow>? spiders, double effMu)
        {
            if (spiders is null) return;
            foreach (var sp in spiders)
            {
                if (string.IsNullOrWhiteSpace(sp.WitnessIdHex) || !Hash128.TryParseHex(sp.WitnessIdHex, out _))
                    continue;
                string srcId = sp.WitnessIdHex.ToLowerInvariant();
                string srcLabel = !string.IsNullOrWhiteSpace(sp.WitnessLabel) ? sp.WitnessLabel.Trim() : srcId;
                double trust = double.IsFinite(sp.Trust) ? Math.Clamp(sp.Trust, 0.05, 1.0) : 0.6;
                double fisher = effMu > 0 ? effMu : 0.5;
                ulong games = (ulong)Math.Max(1.0, sp.Games);
                dst.Add(new RawWitnessSource(
                    WitnessId: srcId,
                    Label: srcLabel,
                    Trust: trust,
                    FisherInfo: fisher,
                    Games: games,
                    Weight: Math.Max(1e-6, fisher * trust * Math.Log2(games + 2.0))));
            }
        }

        if (entity?.ConsensusOut is { Count: > 0 } outRows)
            foreach (var r in outRows)
                AddSpiders(raw, r.Spiders, (double)r.EffMu);
        if (entity?.ConsensusIn is { Count: > 0 } inRows)
            foreach (var r in inRows)
                AddSpiders(raw, r.Spiders, (double)r.EffMu);
        if (entity?.Lexicon?.Readings is { Count: > 0 } readings)
            foreach (var r in readings)
                AddSpiders(raw, r.Spiders, Math.Max(0.1, r.Standing / 2000.0));

        return raw;
    }

    private static IReadOnlyList<ArenaWitnessShareView> FromAbiShares(
        IReadOnlyList<EngineWitnessShare>? shares,
        IReadOnlyDictionary<string, string>? witnessLabels = null)
    {
        if (shares is null || shares.Count == 0)
            return Array.Empty<ArenaWitnessShareView>();

        static string LabelOf(string hex, IReadOnlyDictionary<string, string>? map) =>
            map is not null && map.TryGetValue(hex, out var found) && !string.IsNullOrWhiteSpace(found)
                ? found
                : hex;

        var raw = new List<RawWitnessSource>(shares.Count);
        foreach (var s in shares)
        {
            if (s.Witness == Hash128.Zero) continue;
            string hex = s.Witness.ToHex();
            string lbl = LabelOf(hex, witnessLabels);
            double trust = double.IsFinite(s.Trust) ? Math.Clamp(s.Trust, 0.0, 1.0) : 0.0;
            double fisher = double.IsFinite(s.FisherInfo) && s.FisherInfo > 0.0 ? s.FisherInfo : 0.0;
            double weight = fisher * trust;
            if (weight <= 0.0 && s.ShareBasisPoints > 0)
                weight = s.ShareBasisPoints;
            raw.Add(new RawWitnessSource(hex, lbl, trust, fisher, s.Games, Math.Max(1e-6, weight)));
        }

        if (raw.Count == 0)
            return Array.Empty<ArenaWitnessShareView>();

        int suppliedSum = shares.Where(s => s.Witness != Hash128.Zero).Sum(s => Math.Max(0, s.ShareBasisPoints));
        int uniqueCount = raw.Select(static r => r.WitnessId).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (suppliedSum == ShareBpTotal && uniqueCount == raw.Count && shares.All(s => s.ShareBasisPoints >= 0))
        {
            return shares
                .Where(s => s.Witness != Hash128.Zero)
                .Select(s =>
                {
                    string hex = s.Witness.ToHex();
                    return new ArenaWitnessShareView(
                        WitnessId: hex,
                        Label: LabelOf(hex, witnessLabels),
                        Trust: double.IsFinite(s.Trust) ? s.Trust : 0.0,
                        FisherInfo: double.IsFinite(s.FisherInfo) ? s.FisherInfo : 0.0,
                        Games: s.Games,
                        ShareBp: s.ShareBasisPoints);
                })
                .OrderByDescending(static s => s.ShareBp)
                .ThenBy(static s => s.WitnessId, StringComparer.Ordinal)
                .ToArray();
        }

        return NormalizeShares(raw);
    }

    /// <summary>
    /// Largest-remainder (Hamilton) basis-point normalization guaranteeing Σ share_bp == 10000
    /// whenever one or more contributing sources exist.
    /// </summary>
    private static IReadOnlyList<ArenaWitnessShareView> NormalizeShares(IReadOnlyList<RawWitnessSource> sources)
    {
        if (sources.Count == 0)
            return Array.Empty<ArenaWitnessShareView>();

        var grouped = sources
            .Where(static s => !string.IsNullOrWhiteSpace(s.WitnessId))
            .GroupBy(static s => s.WitnessId.ToLowerInvariant(), StringComparer.Ordinal)
            .Select(static g => new RawWitnessSource(
                WitnessId: g.Key,
                Label: g.Select(static x => x.Label).FirstOrDefault(static l => !string.IsNullOrWhiteSpace(l)) ?? g.Key,
                Trust: g.Max(static x => x.Trust),
                FisherInfo: g.Max(static x => x.FisherInfo),
                Games: g.Max(static x => x.Games),
                Weight: g.Sum(static x => x.Weight > 0.0 && double.IsFinite(x.Weight) ? x.Weight : 0.0)))
            .OrderBy(static s => s.WitnessId, StringComparer.Ordinal)
            .ToArray();

        if (grouped.Length == 0)
            return Array.Empty<ArenaWitnessShareView>();

        double totalWeight = grouped.Sum(static s => s.Weight);
        bool fallbackEqual = totalWeight <= 0.0 || !double.IsFinite(totalWeight);
        if (fallbackEqual) totalWeight = grouped.Length;

        var raw = new double[grouped.Length];
        var bp = new int[grouped.Length];
        int floorSum = 0;
        for (int i = 0; i < grouped.Length; i++)
        {
            double w = fallbackEqual ? 1.0 : grouped[i].Weight;
            raw[i] = (w * ShareBpTotal) / totalWeight;
            bp[i] = (int)Math.Floor(raw[i]);
            floorSum += bp[i];
        }

        int rem = ShareBpTotal - floorSum;
        if (rem > 0)
        {
            var remOrder = Enumerable.Range(0, grouped.Length)
                .OrderByDescending(i => raw[i] - bp[i])
                .ThenBy(i => grouped[i].WitnessId, StringComparer.Ordinal)
                .ToArray();
            for (int k = 0; k < rem && k < remOrder.Length; k++)
                bp[remOrder[k]]++;
        }

        return grouped
            .Select((s, i) => new ArenaWitnessShareView(
                WitnessId: s.WitnessId,
                Label: s.Label,
                Trust: Math.Round(s.Trust, 4),
                FisherInfo: Math.Round(s.FisherInfo, 4),
                Games: s.Games,
                ShareBp: bp[i]))
            .OrderByDescending(static s => s.ShareBp)
            .ThenBy(static s => s.WitnessId, StringComparer.Ordinal)
            .ToArray();
    }

    private static (ulong Mask, IReadOnlyList<string> Banks) InspectHighwayMask(
        string idHex, ExploreEntityResponse? entity, MeshResponse? mesh)
    {
        ulong mask = entity?.EntityMask is { } em ? (ulong)em : 0UL;
        if (mask == 0UL)
        {
            try
            {
                if (!HighwayPerfcache.IsLoaded)
                    HighwayPerfcache.LoadDefault();
                if (Hash128.TryParseHex(idHex, out var id))
                    mask = HighwayPerfcache.MaskForId(id);
            }
            catch
            {
                mask = 0UL;
            }
        }

        var banks = new List<string>();
        if (entity?.Banks is { Count: > 0 } decodedBanks)
        {
            foreach (var kv in decodedBanks.OrderBy(static p => p.Key, StringComparer.Ordinal))
                banks.Add($"{kv.Key}={kv.Value}");
        }
        else if (mask != 0UL)
        {
            // Canonical manifest/banks.tsv bit offsets: kind 8@0, upos 17@8, lexfile 6@25, deprel 6@31, vnrole 6@37, wnframe 6@43
            ulong kind = (mask >> 0) & 0xFFUL;
            ulong upos = (mask >> 8) & 0x1FFFFUL;
            ulong lexfile = (mask >> 25) & 0x3FUL;
            ulong deprel = (mask >> 31) & 0x3FUL;
            ulong vnrole = (mask >> 37) & 0x3FUL;
            ulong wnframe = (mask >> 43) & 0x3FUL;

            if (kind != 0) banks.Add($"kind=0x{kind:x2}");
            if (upos != 0) banks.Add($"upos=0x{upos:x5}");
            if (lexfile != 0) banks.Add($"lexfile=#{lexfile}");
            if (deprel != 0) banks.Add($"deprel=#{deprel}");
            if (vnrole != 0) banks.Add($"vnrole=#{vnrole}");
            if (wnframe != 0) banks.Add($"wnframe=#{wnframe}");
        }

        if (!string.IsNullOrWhiteSpace(entity?.HighwayList))
            banks.Add($"highway={entity.HighwayList}");

        if (banks.Count == 0)
        {
            var hubType = entity?.Type ?? mesh?.HubType;
            if (!string.IsNullOrWhiteSpace(hubType))
                banks.Add($"hub:{hubType}");
            else
                banks.Add("mask:0x0000000000000000");
        }

        return (mask, banks);
    }

    private static CandidateEntity SelectGraphleTarget(string seed, IReadOnlyList<CandidateEntity> pool)
    {
        var readable = pool
            .Where(static c => !LooksLikeHex(c.Label) && c.Label.Length >= 2)
            .ToArray();
        return readable.Length > 0
            ? SelectDeterministic(readable, $"graphle:{seed}")
            : SelectDeterministic(pool, $"graphle:{seed}");
    }

    private static double ComputeConsensusRating(CandidateEntity target, ExploreEntityResponse? entity)
    {
        if (entity?.Senses is { Count: > 0 } senses)
            return (double)senses.Max(static s => s.EffMu);
        if (entity?.ConsensusOut is { Count: > 0 } outRows)
            return (double)outRows.Max(static r => r.EffMu);
        if (entity?.SalientFacts is { Count: > 0 } facts)
            return (double)facts.Max(static f => f.EffMu);
        return target.Standing;
    }

    private static string RedactText(string? value, string targetLabel, string targetIdHex)
    {
        if (string.IsNullOrWhiteSpace(value)) return "[REDACTED]";
        string redacted = value.Trim();
        if (!string.IsNullOrWhiteSpace(targetLabel) && targetLabel.Length >= 2)
            redacted = redacted.Replace(targetLabel, "[REDACTED]", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(targetIdHex))
            redacted = redacted.Replace(targetIdHex, "[REDACTED]", StringComparison.OrdinalIgnoreCase);
        return redacted;
    }
}
