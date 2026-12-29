using Laplace.Api.Contracts;
using Laplace.Engine.Core;
using Snapshot = Laplace.Engine.Core.LaplaceEngineAbi.EntitySnapshot;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed partial class ArenaService
{
    private sealed record DetectiveSelection(
        CandidateEntity ClaimEntity,
        string ClaimSummary,
        EntityRecordResponse? Record,
        ArenaWitnessShareView TrueWitness,
        IReadOnlyList<ArenaWitnessCandidate> Candidates,
        IReadOnlyList<ArenaWitnessShareView> AllWitnesses);

    private sealed record HighwaySelection(
        CandidateEntity Start,
        MeshResponse? StartMesh,
        IReadOnlyList<MeshLink> StartNeighbors,
        CandidateEntity Target,
        string? TargetHubType,
        int? HintHops);

    public Task<ArenaChallengeResponse> GetChallengeAsync(string? mode, string? seed, CancellationToken ct) =>
        Task.FromResult(_substrate.ReadSnapshot(view => Challenge(view, mode, seed, ct), ct));

    private ArenaChallengeResponse Challenge(Snapshot view, string? mode, string? seed, CancellationToken ct)
    {
        string normalizedMode = NormalizeMode(mode);
        string normalizedSeed = NormalizeSeed(seed);
        string token = ComputeChallengeToken(normalizedMode, normalizedSeed);

        var pool = LoadCandidatePool(view);
        if (pool.Count == 0)
            throw new SubstrateUnavailableException("No substrate entities are available for an Arena challenge.");

        switch (normalizedMode)
        {
            case "highway_race":
                return BuildHighwayChallenge(view, normalizedSeed, token, pool, ct);
            case "graphle":
                return BuildGraphleChallenge(view, normalizedSeed, token, pool, ct);
            case "provenance_detective":
                return BuildProvenanceDetectiveChallenge(view, normalizedSeed, token, pool, ct);
            default:
                throw new ArgumentException($"Unsupported arena challenge mode '{mode}'.", nameof(mode));
        }
    }

    public Task<ArenaVerifyResponse> VerifyChallengeAsync(
        string mode, string? seed, string guess, CancellationToken ct, bool reveal = false) =>
        Task.FromResult(_substrate.ReadSnapshot(view => Verify(view, mode, seed, guess, ct, reveal), ct));

    private ArenaVerifyResponse Verify(Snapshot view, string mode, string? seed, string guess, CancellationToken ct, bool reveal)
    {
        string normalizedMode = NormalizeMode(mode);
        string normalizedSeed = NormalizeSeed(seed);
        string trimmedGuess = (guess ?? string.Empty).Trim();

        if (!reveal && string.IsNullOrWhiteSpace(trimmedGuess))
            throw new ArgumentException("Field 'guess' is required unless 'reveal' is true.", nameof(guess));

        var pool = LoadCandidatePool(view);
        if (pool.Count == 0)
            throw new SubstrateUnavailableException("No substrate entities are available for challenge verification.");

        if (normalizedMode == "provenance_detective")
        {
            var selection = SelectDetective(view, normalizedSeed, pool, ct);
            bool matched = !string.IsNullOrWhiteSpace(trimmedGuess) && (
                string.Equals(trimmedGuess, selection.TrueWitness.WitnessId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmedGuess, selection.TrueWitness.Label, StringComparison.OrdinalIgnoreCase));

            var shares = selection.AllWitnesses;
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
            var hw = SelectHighwayChallenge(view, normalizedSeed, pool, ct);
            target = hw.Target;
        }

        string? guessIdHex = null;
        double[]? guessCoord = null;
        if (!string.IsNullOrWhiteSpace(trimmedGuess))
        {
            if (Hash128.TryParseHex(trimmedGuess, out var parsedGuess))
            {
                guessIdHex = parsedGuess.ToHex();
                var gEnt = ReadEntity(view, guessIdHex, 4, 4);
                if (gEnt?.Physicalities is { Count: > 0 } phys)
                    guessCoord = [phys[0].X, phys[0].Y, phys[0].Z, phys[0].M];
            }
            else
            {
                var gSide = ResolveSide(view, trimmedGuess, ct);
                guessIdHex = gSide.IdHex;
                guessCoord = gSide.Coord;
            }
        }

        bool correct = !string.IsNullOrWhiteSpace(trimmedGuess) && (
            string.Equals(trimmedGuess, target.Label, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmedGuess, target.IdHex, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(guessIdHex, target.IdHex, StringComparison.OrdinalIgnoreCase));

        var targetEntity = ReadEntity(view, target.IdHex, 24, 24);

        double[] targetCoord = ResolveTargetCoord(view, target, targetEntity);
        double? distance4d = guessCoord is not null ? Distance4d(guessCoord, targetCoord) : null;

        var entityShares = BuildEntityShares(view, targetEntity);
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

    private HighwaySelection SelectHighwayChallenge(
        Snapshot view, string seed, IReadOnlyList<CandidateEntity> pool, CancellationToken ct)
    {
        var start = SelectDeterministic(pool, $"highway_race_start:{seed}");
        var startMesh = SubstrateClient.Mesh(view, start.IdHex, 40, 40);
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
            var hop1Mesh = SubstrateClient.Mesh(view, hop1Pick.Id, 40, 40);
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

    private ArenaChallengeResponse BuildHighwayChallenge(
        Snapshot view, string seed, string token, IReadOnlyList<CandidateEntity> pool, CancellationToken ct)
    {
        var hw = SelectHighwayChallenge(view, seed, pool, ct);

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

    private ArenaChallengeResponse BuildGraphleChallenge(
        Snapshot view, string seed, string token, IReadOnlyList<CandidateEntity> pool, CancellationToken ct)
    {
        var target = SelectGraphleTarget(seed, pool);
        var entity = ReadEntity(view, target.IdHex, 24, 16);
        var mesh = SubstrateClient.Mesh(view, target.IdHex, 24, 24);
        var record = ReadRecord(view, target.IdHex);

        double[] coord = ResolveTargetCoord(view, target, entity);
        double radius = Norm4d(coord);
        string quadrant = FormatQuadrant(coord);

        short? tier = entity?.Tier;
        if (tier is null && !LooksLikeHex(target.Label))
        {
            var dec = _decompose.Decompose(target.Label);
            if (dec.Nodes.Count > 0) tier = dec.Nodes.Max(static n => n.Tier);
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

    private ArenaChallengeResponse BuildProvenanceDetectiveChallenge(
        Snapshot view, string seed, string token, IReadOnlyList<CandidateEntity> pool, CancellationToken ct)
    {
        var selection = SelectDetective(view, seed, pool, ct);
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

    private DetectiveSelection SelectDetective(
        Snapshot view, string seed, IReadOnlyList<CandidateEntity> pool, CancellationToken ct)
    {
        var claimEntity = SelectDeterministic(pool, $"provenance_detective_claim:{seed}");
        var entity = ReadEntity(view, claimEntity.IdHex, 30, 30);
        var mesh = SubstrateClient.Mesh(view, claimEntity.IdHex, 30, 30);
        var record = ReadRecord(view, claimEntity.IdHex);
        var catalog = view.WitnessLabels();
        var realWitnesses = FromAbiShares(EntityAttribution(view, entity), catalog);
        if (realWitnesses.Count == 0)
            throw new SubstrateUnavailableException("The selected claim has no attributable witness.");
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

        foreach (var (sid, name) in catalog.OrderBy(p => p.Value, StringComparer.Ordinal).ThenBy(p => p.Key, StringComparer.Ordinal))
        {
            if (candidatePool.Count >= 4) break;
            if (usedIds.Contains(sid) || usedLabels.Contains(name)) continue;
            usedIds.Add(sid);
            usedLabels.Add(name);
            candidatePool.Add(new ArenaWitnessCandidate(sid, name, "source"));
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

    private static EngineWitnessShare[] EntityAttribution(Snapshot view, params ExploreEntityResponse?[] entities)
    {
        var claims = new HashSet<Hash128>();
        void Add(string? hex)
        {
            if (hex != null) claims.Add(Hash128.ParseHex(hex));
        }
        foreach (var entity in entities)
        {
            if (entity == null) continue;
            foreach (var item in entity.Evidence) Add(item.ClaimId);
            foreach (var item in entity.ConsensusOut.Concat(entity.ConsensusIn)) Add(item.ClaimIdHex);
            if (entity.Lexicon?.Readings is { } readings)
                foreach (var item in readings) Add(item.ClaimId);
        }
        return claims.Count == 0 ? [] : view.Attribution(claims.OrderBy(id => id.ToHex(), StringComparer.Ordinal).ToArray());
    }

    private static IReadOnlyList<ArenaWitnessShareView> BuildEntityShares(Snapshot view, ExploreEntityResponse? entity) =>
        FromAbiShares(EntityAttribution(view, entity), view.WitnessLabels());

    private static IReadOnlyList<ArenaWitnessShareView> FromAbiShares(
        IReadOnlyList<EngineWitnessShare>? shares, IReadOnlyDictionary<string, string>? labels = null)
    {
        if (shares == null || shares.Count == 0) return [];
        if (shares.Any(s => s.Witness == Hash128.Zero || s.ShareBasisPoints < 0 ||
            !double.IsFinite(s.Trust) || !double.IsFinite(s.FisherInfo)) ||
            shares.Sum(s => s.ShareBasisPoints) != ShareBpTotal || shares.Select(s => s.Witness).Distinct().Count() != shares.Count)
            throw new InvalidDataException("Invalid native witness attribution.");
        return shares.Select(s =>
        {
            string id = s.Witness.ToHex();
            return new ArenaWitnessShareView(id, labels?.GetValueOrDefault(id) ?? id,
                s.Trust, s.FisherInfo, s.Games, s.ShareBasisPoints);
        }).OrderByDescending(s => s.ShareBp).ThenBy(s => s.WitnessId, StringComparer.Ordinal).ToArray();
    }

    private static (ulong Mask, IReadOnlyList<string> Banks) InspectHighwayMask(
        string idHex, ExploreEntityResponse? entity, MeshResponse? mesh)
    {
        ulong mask = entity?.EntityMask is { } em ? (ulong)em : 0UL;
        if (mask == 0UL)
        {
            if (!HighwayPerfcache.IsLoaded) HighwayPerfcache.LoadDefault();
            if (Hash128.TryParseHex(idHex, out var id)) mask = HighwayPerfcache.MaskForId(id);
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
