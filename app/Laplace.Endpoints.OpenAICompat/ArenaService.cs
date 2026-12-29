using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Laplace.Api.Contracts;
using Laplace.Engine.Core;
using Snapshot = Laplace.Engine.Core.LaplaceEngineAbi.EntitySnapshot;

namespace Laplace.Endpoints.OpenAICompat;

#region Arena Contracts

public sealed record ArenaDecomposeNodeView(
    [property: JsonPropertyName("ordinal")] uint Ordinal,
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("tier")] byte Tier);

public sealed record ArenaEntitySummary(
    [property: JsonPropertyName("id_hex")] string IdHex,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("tier")] short? Tier,
    [property: JsonPropertyName("hub_type")] string? HubType,
    [property: JsonPropertyName("witnessed")] bool Witnessed,
    [property: JsonPropertyName("coord")] IReadOnlyList<double> Coord,
    [property: JsonPropertyName("record")] EntityRecordResponse? Record,
    [property: JsonPropertyName("nodes")] IReadOnlyList<ArenaDecomposeNodeView> Nodes);

public sealed record ArenaBridgeHopView(
    [property: JsonPropertyName("bridge_id")] string BridgeId,
    [property: JsonPropertyName("bridge_label")] string BridgeLabel,
    [property: JsonPropertyName("relation_a")] string RelationA,
    [property: JsonPropertyName("relation_b")] string RelationB,
    [property: JsonPropertyName("claim_id_a")] string? ClaimIdA,
    [property: JsonPropertyName("claim_id_b")] string? ClaimIdB,
    [property: JsonPropertyName("eff_mu")] double EffMu,
    [property: JsonPropertyName("witnesses")] long Witnesses,
    [property: JsonPropertyName("source")] string Source);

public sealed record ArenaWitnessShareView(
    [property: JsonPropertyName("witness_id")] string WitnessId,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("trust")] double Trust,
    [property: JsonPropertyName("fisher_info")] double FisherInfo,
    [property: JsonPropertyName("games")] ulong Games,
    [property: JsonPropertyName("share_bp")] int ShareBp);

public sealed record ArenaCombineResponse(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("side_a")] ArenaEntitySummary SideA,
    [property: JsonPropertyName("side_b")] ArenaEntitySummary SideB,
    [property: JsonPropertyName("novel_merkle_id")] string NovelMerkleId,
    [property: JsonPropertyName("midpoint_4d")] IReadOnlyList<double> Midpoint4d,
    [property: JsonPropertyName("midpoint_radius")] double MidpointRadius,
    [property: JsonPropertyName("distance_4d")] double Distance4d,
    [property: JsonPropertyName("bridges")] IReadOnlyList<ArenaBridgeHopView> Bridges,
    [property: JsonPropertyName("shared_tape")] IReadOnlyList<TapeRow> SharedTape,
    [property: JsonPropertyName("synthesis_summary")] string? SynthesisSummary,
    [property: JsonPropertyName("synthesis_firmware")] string? SynthesisFirmware,
    [property: JsonPropertyName("shares")] IReadOnlyList<ArenaWitnessShareView> Shares,
    [property: JsonPropertyName("shares_total_bp")] int SharesTotalBp);

public sealed record ArenaEntityRef(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("hub_type")] string? HubType,
    [property: JsonPropertyName("neighbors")] IReadOnlyList<MeshLink> Neighbors);

public sealed record ArenaGraphleRedactedNeighbor(
    [property: JsonPropertyName("relation")] string Relation,
    [property: JsonPropertyName("redacted_label")] string RedactedLabel,
    [property: JsonPropertyName("eff_mu")] decimal? EffMu,
    [property: JsonPropertyName("witnesses")] long Witnesses);

public sealed record ArenaGraphleClues(
    [property: JsonPropertyName("tier")] short? Tier,
    [property: JsonPropertyName("mask_u64")] ulong MaskU64,
    [property: JsonPropertyName("mask_hex")] string MaskHex,
    [property: JsonPropertyName("highway_banks")] IReadOnlyList<string> HighwayBanks,
    [property: JsonPropertyName("quadrant")] string Quadrant,
    [property: JsonPropertyName("coord")] IReadOnlyList<double> Coord,
    [property: JsonPropertyName("radius")] double Radius,
    [property: JsonPropertyName("label_length")] int LabelLength,
    [property: JsonPropertyName("redacted_pattern")] string RedactedPattern,
    [property: JsonPropertyName("hub_type")] string? HubType,
    [property: JsonPropertyName("confirmed")] long Confirmed,
    [property: JsonPropertyName("contested")] long Contested,
    [property: JsonPropertyName("refuted")] long Refuted,
    [property: JsonPropertyName("thin")] long Thin,
    [property: JsonPropertyName("redacted_neighbors")] IReadOnlyList<ArenaGraphleRedactedNeighbor> RedactedNeighbors);

public sealed record ArenaWitnessCandidate(
    [property: JsonPropertyName("witness_id")] string WitnessId,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("kind")] string Kind);

public sealed record ArenaProvenanceDetectiveClue(
    [property: JsonPropertyName("claim_entity_id")] string ClaimEntityId,
    [property: JsonPropertyName("claim_entity_label")] string ClaimEntityLabel,
    [property: JsonPropertyName("claim_summary")] string ClaimSummary,
    [property: JsonPropertyName("record")] EntityRecordResponse? Record,
    [property: JsonPropertyName("candidates")] IReadOnlyList<ArenaWitnessCandidate> Candidates);

public sealed record ArenaChallengeResponse(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("seed")] string Seed,
    [property: JsonPropertyName("challenge_token")] string ChallengeToken,
    [property: JsonPropertyName("instructions")] string Instructions,
    [property: JsonPropertyName("start")] ArenaEntityRef? Start = null,
    [property: JsonPropertyName("target")] ArenaEntityRef? Target = null,
    [property: JsonPropertyName("optimal_hint_hops")] int? OptimalHintHops = null,
    [property: JsonPropertyName("graphle")] ArenaGraphleClues? Graphle = null,
    [property: JsonPropertyName("detective")] ArenaProvenanceDetectiveClue? Detective = null);

public sealed record ArenaHighwayStepResponse(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("valid")] bool Valid,
    [property: JsonPropertyName("message")] string? Message,
    [property: JsonPropertyName("current_id")] string CurrentId,
    [property: JsonPropertyName("next_id")] string NextId,
    [property: JsonPropertyName("target_id")] string TargetId,
    [property: JsonPropertyName("step_count")] int StepCount,
    [property: JsonPropertyName("reached_target")] bool ReachedTarget,
    [property: JsonPropertyName("next_entity")] ArenaEntityRef? NextEntity,
    [property: JsonPropertyName("target_record")] EntityRecordResponse? TargetRecord,
    [property: JsonPropertyName("shares")] IReadOnlyList<ArenaWitnessShareView> Shares,
    [property: JsonPropertyName("shares_total_bp")] int SharesTotalBp,
    [property: JsonPropertyName("error"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ErrorBody? Error = null);

public sealed record ArenaVerifyResponse(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("seed")] string Seed,
    [property: JsonPropertyName("correct")] bool Correct,
    [property: JsonPropertyName("target_id")] string? TargetId,
    [property: JsonPropertyName("target_label")] string? TargetLabel,
    [property: JsonPropertyName("consensus_rating")] double ConsensusRating,
    [property: JsonPropertyName("guess_id")] string? GuessId,
    [property: JsonPropertyName("distance_4d")] double? Distance4d,
    [property: JsonPropertyName("shares")] IReadOnlyList<ArenaWitnessShareView> Shares,
    [property: JsonPropertyName("shares_total_bp")] int SharesTotalBp);

public sealed record ArenaBlindSlotView(
    [property: JsonPropertyName("slot")] string Slot,
    [property: JsonPropertyName("response")] string Response,
    [property: JsonPropertyName("prompt_id")] string PromptId,
    [property: JsonPropertyName("response_id")] string? ResponseId,
    [property: JsonPropertyName("top_salience")] double TopSalience,
    [property: JsonPropertyName("mean_confidence")] double MeanConfidence,
    [property: JsonPropertyName("wall_us")] ulong WallUs,
    [property: JsonPropertyName("db_probes")] ulong DbProbes,
    [property: JsonPropertyName("tokens_out")] uint TokensOut,
    [property: JsonPropertyName("ooda_rounds_run")] int OodaRoundsRun,
    [property: JsonPropertyName("ooda_verified")] bool OodaVerified);

public sealed record ArenaBlindRevealSide(
    [property: JsonPropertyName("slot")] string Slot,
    [property: JsonPropertyName("firmware")] string Firmware,
    [property: JsonPropertyName("firmware_id")] string? FirmwareId,
    [property: JsonPropertyName("disposition")] string Disposition,
    [property: JsonPropertyName("shares")] IReadOnlyList<ArenaWitnessShareView> Shares,
    [property: JsonPropertyName("shares_total_bp")] int SharesTotalBp);

public sealed record ArenaBlindMatchupResponse(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("prompt")] string Prompt,
    [property: JsonPropertyName("left")] ArenaBlindSlotView Left,
    [property: JsonPropertyName("right")] ArenaBlindSlotView Right,
    [property: JsonPropertyName("reveal_left")] ArenaBlindRevealSide RevealLeft,
    [property: JsonPropertyName("reveal_right")] ArenaBlindRevealSide RevealRight,
    [property: JsonPropertyName("swapped")] bool Swapped);

#endregion

/// <summary>
/// Live substrate service for the Knowledge Arena and Constructive Discovery (<c>COMBINE(A, B)</c>).
/// Every challenge, hop validation, clue, bridge, and blind matchup reads directly from the live substrate.
/// </summary>
internal sealed partial class ArenaService
{
    private const int ShareBpTotal = 10000;

    private readonly SubstrateClient _substrate;
    private readonly ExploreDecomposeService _decompose;
    private readonly IConversationTurns _turns;

    public ArenaService(
        SubstrateClient substrate,
        ExploreDecomposeService decompose,
        IConversationTurns turns)
    {
        _substrate = substrate ?? throw new ArgumentNullException(nameof(substrate));
        _decompose = decompose ?? throw new ArgumentNullException(nameof(decompose));
        _turns = turns ?? throw new ArgumentNullException(nameof(turns));
    }

    private sealed record CandidateEntity(string IdHex, string Label, double Standing, long Witnesses);

    private sealed record ResolvedSide(
        string Input,
        string IdHex,
        Hash128 Hash,
        string Label,
        short? Tier,
        double[] Coord,
        IReadOnlyList<ArenaDecomposeNodeView> Nodes);


    private ResolvedSide ResolveSide(Snapshot view, string input, CancellationToken ct)
    {
        if (Hash128.TryParseHex(input, out var hexId))
        {
            string hex = hexId.ToHex();
            var entity = view.Entity(new(new(hexId, default, default, 0, 0, 0, 1), 0, 0, 0, 160))
                ?? throw new ArgumentException("Unknown Arena entity.", nameof(input));
            double[] coord = [entity.X, entity.Y, entity.Z, entity.M];
            string label = BestLabel(entity.Entity.Text, hex);
            return new ResolvedSide(input, hex, hexId, label, entity.Tier, coord,
                [new ArenaDecomposeNodeView(0, hex, label, checked((byte)entity.Tier))]);
        }


        ct.ThrowIfCancellationRequested();
        var anchor = _decompose.ComputeAnchor(input);
        var idHash = Hash128.ParseHex(anchor.WordIdHex);
        var decomposition = anchor.Decomposition
            .Select(static n => new ArenaDecomposeNodeView(n.Ordinal, n.IdHex, n.Label, n.Tier))
            .ToArray();
        short? tier = decomposition.Length > 0 ? decomposition.Max(static n => (short)n.Tier) : null;
        return new ResolvedSide(input, idHash.ToHex(), idHash, input, tier,
            [anchor.Cx, anchor.Cy, anchor.Cz, anchor.Cm], decomposition);
    }

    // Resolve only the revision-scoped candidate catalog. No challenge,
    // prompt, user choice or response is generated during startup.
    internal Task<int> LoadCatalogAsync(CancellationToken ct) =>
        Task.FromResult(_substrate.ReadSnapshot(view => LoadCandidatePool(view).Count, ct));

    private static IReadOnlyList<CandidateEntity> LoadCandidatePool(Snapshot view)
    {
        var map = new Dictionary<string, CandidateEntity>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string? idHex, string? label, double standing, long witnesses)
        {
            if (string.IsNullOrWhiteSpace(idHex) || !Hash128.TryParseHex(idHex, out var h))
                return;
            string hex = h.ToHex();
            string cleanLabel = !string.IsNullOrWhiteSpace(label) ? label.Trim() : hex;
            if (map.TryGetValue(hex, out var prev))
            {
                string chosenLabel = LooksLikeHex(prev.Label) && !LooksLikeHex(cleanLabel) ? cleanLabel : prev.Label;
                map[hex] = new CandidateEntity(hex, chosenLabel, Math.Max(prev.Standing, standing), Math.Max(prev.Witnesses, witnesses));
            }
            else
            {
                map[hex] = new CandidateEntity(hex, cleanLabel, standing, witnesses);
            }
        }

        // The same band reader supplies the catalog's top relations. Retain
        // the complete per-band pool under the request's substrate revision.
        var bands = SubstrateClient.ProjectLeaders(view.Leaders([1, 2, 3, 4], 40, null));
        if (bands.Count > 0)
        {
            foreach (var band in bands)
            {
                foreach (var row in band.Rows)
                {
                    AddCandidate(row.SubjectId, row.Subject, (double)row.EffMu, row.Witnesses);
                    AddCandidate(row.ObjectId, row.Object, (double)row.EffMu, row.Witnesses);
                }
                if (band.Claims is { Count: > 0 } claims)
                {
                    foreach (var claim in claims)
                    {
                        foreach (var part in claim.Parts)
                        {
                            if (!string.IsNullOrWhiteSpace(part.Label))
                                AddCandidate(part.Id, part.Label, claim.Confidence, claim.Witnesses);
                        }
                    }
                }
            }
        }


        // Prefer readable entities when enough exist; keep deterministic ordering by IdHex.
        var readable = map.Values
            .Where(static c => !LooksLikeHex(c.Label) && c.Label.Any(char.IsLetterOrDigit))
            .OrderBy(static c => c.IdHex, StringComparer.Ordinal)
            .ToArray();

        return readable.Length >= 2
            ? readable
            : map.Values.OrderBy(static c => c.IdHex, StringComparer.Ordinal).ToArray();
    }

    private static double[] ResolveTargetCoord(Snapshot view, CandidateEntity target, ExploreEntityResponse? entity)
    {
        if (entity?.Physicalities is { Count: > 0 } p)
            return [p[0].X, p[0].Y, p[0].Z, p[0].M];
        var id = Hash128.ParseHex(target.IdHex);
        var point = view.Entity(new(new(id, default, default, 0, 0, 0, 1), 0, 0, 0, 160))
            ?? throw new SubstrateUnavailableException("Missing coordinate for the Arena target.");
        return [point.X, point.Y, point.Z, point.M];
    }

    private static EntityRecordResponse ReadRecord(Snapshot view, string hex) =>
        SubstrateClient.Record(view, hex, Convert.FromHexString(hex));

    private static ExploreEntityResponse? ReadEntity(Snapshot view, string hex, int consensus, int evidence) =>
        SubstrateClient.EntityPage(view, hex, new ExploreEntityReadOptions(consensus, evidence));

    private static CandidateEntity SelectDeterministic(IReadOnlyList<CandidateEntity> pool, string key)
    {
        ulong idx = SeedHashU64(key) % (ulong)pool.Count;
        return pool[(int)idx];
    }

    private static ulong SeedHashU64(string key) =>
        Hash128.Blake3(Encoding.UTF8.GetBytes(key)).Hi;

    private static string ComputeChallengeToken(string mode, string seed) =>
        Hash128.Blake3(Encoding.UTF8.GetBytes($"arena-token:{mode}:{seed}")).ToHex();

    private static string NormalizeMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
            return "highway_race";
        string norm = mode.Trim().ToLowerInvariant().Replace('-', '_');
        return norm switch
        {
            "highway_race" or "highway" => "highway_race",
            "graphle" => "graphle",
            "provenance_detective" or "detective" => "provenance_detective",
            _ => throw new ArgumentException(
                $"Unknown Arena mode '{mode}'. Expected highway_race, graphle, or provenance_detective.",
                nameof(mode)),
        };
    }

    private static string NormalizeSeed(string? seed) =>
        string.IsNullOrWhiteSpace(seed)
            ? DateTimeOffset.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture)
            : seed.Trim();

    private static string NormalizeFirmware(string? firmware, string paramName)
    {
        if (string.IsNullOrWhiteSpace(firmware))
            throw new ArgumentException($"Field '{paramName}' is required.", paramName);
        string norm = firmware.Trim().ToLowerInvariant();
        if (!ModelCatalog.FirmwareProfiles.Contains(norm, StringComparer.Ordinal))
            throw new ArgumentException(
                $"Unknown firmware '{firmware}'. Supported: {string.Join(", ", ModelCatalog.FirmwareProfiles)}.",
                paramName);
        return norm;
    }

    private static MeshLink[] CombineMeshLinks(MeshResponse? mesh)
    {
        if (mesh is null) return Array.Empty<MeshLink>();
        var list = new List<MeshLink>(mesh.BelongsTo.Count + mesh.Roster.Count);
        list.AddRange(mesh.BelongsTo);
        list.AddRange(mesh.Roster);
        return list.ToArray();
    }

    private static double[] SelectCoord(double[] decomposedCoord, SubstrateClient.EntityHeader entity)
    {
        if (entity?.Physicalities is { Count: > 0 } phys)
            return [phys[0].X, phys[0].Y, phys[0].Z, phys[0].M];
        return decomposedCoord;
    }

    private static double[] ComputeMidpoint4d(double[] a, double[] b) =>
        Math4d.Centroid(new[] { a[0], a[1], a[2], a[3], b[0], b[1], b[2], b[3] });

    private static double Norm4d(double[] v) =>
        Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2] + v[3] * v[3]);

    private static double Distance4d(double[] a, double[] b)
    {
        double dx = a[0] - b[0];
        double dy = a[1] - b[1];
        double dz = a[2] - b[2];
        double dm = a[3] - b[3];
        return Math.Sqrt(dx * dx + dy * dy + dz * dz + dm * dm);
    }

    private static string FormatQuadrant(double[] c)
    {
        static char Sign(double v) => v >= 0.0 ? '+' : '-';
        return $"({Sign(c[0])}x, {Sign(c[1])}y, {Sign(c[2])}z, {Sign(c[3])}m)";
    }

    private static Hash128 ComposeMerklePair(Hash128 a, Hash128 b) =>
        Hash128.Merkle(0, [a, b]);

    private static string DeterministicLabelIdHex(string label) =>
        Hash128.Text(label).ToHex();

    private static bool LooksLikeHex(string? text) =>
        !string.IsNullOrWhiteSpace(text) && text.Length == 32 && text.All(Uri.IsHexDigit);

    private static string BestLabel(params string?[] candidates)
    {
        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c) && !LooksLikeHex(c))
                return c.Trim();
        }
        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c))
                return c.Trim();
        }
        return string.Empty;
    }

}
