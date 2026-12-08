using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Laplace.Api.Contracts;
using Laplace.Engine.Core;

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

    private static readonly string[] FallbackProbeTerms =
    [
        "whale", "cetacean", "dog", "chess", "king",
        "water", "light", "tree", "star", "music",
    ];

    private static readonly TimeSpan CandidatePoolTtl = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim _poolGate = new(1, 1);
    private IReadOnlyList<CandidateEntity>? _cachedPool;
    private DateTimeOffset _poolCachedAt;

    private readonly ISubstrateClient _substrate;
    private readonly ExploreDecomposeService _decompose;
    private readonly IConversationTurns _turns;

    public ArenaService(
        ISubstrateClient substrate,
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

    private sealed record RawWitnessSource(
        string WitnessId,
        string Label,
        double Trust,
        double FisherInfo,
        ulong Games,
        double Weight);

    private async Task<ResolvedSide> ResolveSideAsync(string input, CancellationToken ct)
    {
        if (Hash128.TryParseHex(input, out var hexId))
        {
            string hex = hexId.ToHex();
            var entity = await TrySubstrateAsync(() => _substrate.ExploreEntityAsync(hex, 8, 8, ct), ct).ConfigureAwait(false);
            double[] coord = entity?.Physicalities is { Count: > 0 } p
                ? [p[0].X, p[0].Y, p[0].Z, p[0].M]
                : [0.0, 0.0, 0.0, 0.0];
            string label = BestLabel(entity?.Label, hex);
            var nodes = new List<ArenaDecomposeNodeView>
            {
                new(0, hex, label, (byte)(entity?.Tier ?? 2))
            };
            return new ResolvedSide(input, hex, hexId, label, entity?.Tier, coord, nodes);
        }

        try
        {
            var decomp = _decompose.Decompose(input);
            var anchor = _decompose.ComputeAnchor(input);
            var idHash = Hash128.ParseHex(decomp.RootIdHex);
            var nodes = decomp.Nodes
                .Select(static n => new ArenaDecomposeNodeView(n.Ordinal, n.IdHex, n.Label, n.Tier))
                .ToArray();
            short? maxTier = nodes.Length > 0 ? nodes.Max(static n => (short)n.Tier) : null;
            return new ResolvedSide(
                input,
                decomp.RootIdHex.ToLowerInvariant(),
                idHash,
                input,
                maxTier,
                [anchor.Cx, anchor.Cy, anchor.Cz, anchor.Cm],
                nodes);
        }
        catch (InvalidOperationException)
        {
            var resolved = await TrySubstrateAsync(() => _substrate.ResolveTopicAsync(input, ct), ct).ConfigureAwait(false);
            if (resolved is { } topic)
            {
                var id = Hash128.FromBytes(topic.Id);
                return new ResolvedSide(input, id.ToHex(), id, topic.Label, 2, [0.0, 0.0, 0.0, 0.0],
                    [new ArenaDecomposeNodeView(0, id.ToHex(), topic.Label, 2)]);
            }
            var fallback = Hash128.Blake3(Encoding.UTF8.GetBytes(input));
            return new ResolvedSide(input, fallback.ToHex(), fallback, input, 2, [0.0, 0.0, 0.0, 0.0],
                [new ArenaDecomposeNodeView(0, fallback.ToHex(), input, 2)]);
        }
    }

    private async Task<IReadOnlyList<CandidateEntity>> LoadCandidatePoolAsync(CancellationToken ct)
    {
        if (_cachedPool is { Count: > 0 } cached && DateTimeOffset.UtcNow - _poolCachedAt < CandidatePoolTtl)
            return cached;

        await _poolGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cachedPool is { Count: > 0 } refilled && DateTimeOffset.UtcNow - _poolCachedAt < CandidatePoolTtl)
                return refilled;

            var loaded = await LoadCandidatePoolCoreAsync(ct).ConfigureAwait(false);
            if (loaded.Count > 0)
            {
                _cachedPool = loaded;
                _poolCachedAt = DateTimeOffset.UtcNow;
            }
            return loaded;
        }
        finally
        {
            _poolGate.Release();
        }
    }

    private async Task<IReadOnlyList<CandidateEntity>> LoadCandidatePoolCoreAsync(CancellationToken ct)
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

        var leadersTask = TrySubstrateAsync(() => _substrate.LeadersAsync([1, 2, 3, 4], 40, ct), ct);
        var catalogTask = TrySubstrateAsync(() => _substrate.ExploreCatalogAsync(ct), ct);
        await Task.WhenAll(leadersTask, catalogTask).ConfigureAwait(false);

        if (leadersTask.Result is { } bands)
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

        if (catalogTask.Result is { } catalog)
        {
            foreach (var edge in catalog.TopRelations)
            {
                AddCandidate(edge.SubjectIdHex, edge.Subject, (double)edge.EffectiveMu, edge.Witnesses);
                AddCandidate(edge.ObjectIdHex, edge.Object, (double)edge.EffectiveMu, edge.Witnesses);
            }
        }

        // Thin DB fallback: decompose & probe curated/featured terms live through ExploreResolve / Mesh / EntityRecord.
        if (map.Count < 4)
        {
            var probeTerms = (catalogTask.Result?.FeaturedRefs ?? Array.Empty<string>())
                .Concat(FallbackProbeTerms)
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var term in probeTerms)
            {
                if (map.Count >= 12) break;
                var resolved = await TrySubstrateAsync(() => _substrate.ExploreResolveAsync(term, ct), ct).ConfigureAwait(false);
                if (resolved is not null)
                {
                    AddCandidate(resolved.IdHex, resolved.Label, resolved.Exists ? 1500.0 : 0.0, resolved.Exists ? 1 : 0);
                    var mesh = await TrySubstrateAsync(() => _substrate.MeshAsync(resolved.IdHex, 16, 16, ct), ct).ConfigureAwait(false);
                    foreach (var link in CombineMeshLinks(mesh))
                        AddCandidate(link.Id, link.Label, (double)(link.EffMu ?? 0m), link.Witnesses);
                    continue;
                }

                var side = await ResolveSideAsync(term, ct).ConfigureAwait(false);
                var rec = await TrySubstrateAsync(() => _substrate.EntityRecordAsync(side.IdHex, ct), ct).ConfigureAwait(false);
                var sideMesh = await TrySubstrateAsync(() => _substrate.MeshAsync(side.IdHex, 16, 16, ct), ct).ConfigureAwait(false);
                long recTotal = rec is null ? 0 : rec.Confirmed + rec.Contested + rec.Refuted + rec.Thin;
                if (recTotal > 0 || (sideMesh is not null && (sideMesh.BelongsTo.Count > 0 || sideMesh.Roster.Count > 0)))
                {
                    AddCandidate(side.IdHex, side.Label, 1500.0, Math.Max(1, recTotal));
                    foreach (var link in CombineMeshLinks(sideMesh))
                        AddCandidate(link.Id, link.Label, (double)(link.EffMu ?? 0m), link.Witnesses);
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

    private async Task<double[]> ResolveTargetCoordAsync(
        CandidateEntity target, ExploreEntityResponse? entity, CancellationToken ct)
    {
        if (entity?.Physicalities is { Count: > 0 } p)
            return [p[0].X, p[0].Y, p[0].Z, p[0].M];

        if (!LooksLikeHex(target.Label))
        {
            try
            {
                var anchor = _decompose.ComputeAnchor(target.Label);
                return [anchor.Cx, anchor.Cy, anchor.Cz, anchor.Cm];
            }
            catch (InvalidOperationException)
            {
                // Fall back to resolved side below.
            }
        }

        var side = await ResolveSideAsync(target.IdHex, ct).ConfigureAwait(false);
        return side.Coord;
    }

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

    private static double[] SelectCoord(double[] decomposedCoord, ExploreEntityResponse? entity)
    {
        if (entity?.Physicalities is { Count: > 0 } phys)
            return [phys[0].X, phys[0].Y, phys[0].Z, phys[0].M];
        return decomposedCoord;
    }

    private static double[] ComputeMidpoint4d(double[] a, double[] b)
    {
        try
        {
            return Math4d.Centroid(new[] { a[0], a[1], a[2], a[3], b[0], b[1], b[2], b[3] });
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return
            [
                (a[0] + b[0]) * 0.5,
                (a[1] + b[1]) * 0.5,
                (a[2] + b[2]) * 0.5,
                (a[3] + b[3]) * 0.5,
            ];
        }
    }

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

    private static Hash128 ComposeMerklePair(Hash128 a, Hash128 b)
    {
        try
        {
            return HashComposer.ComputeMerkleId(2, [a, b]);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            var buf = new byte[32];
            a.WriteBytes(buf.AsSpan(0, 16));
            b.WriteBytes(buf.AsSpan(16, 16));
            return Hash128.Blake3(buf);
        }
    }

    private static string DeterministicLabelIdHex(string label) =>
        Hash128.Blake3(Encoding.UTF8.GetBytes(label)).ToHex();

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

    private static async Task<T?> TrySubstrateAsync<T>(Func<Task<T>> op, CancellationToken ct)
    {
        try
        {
            return await op().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (SubstrateUnavailableException)
        {
            throw;
        }
        catch (SubstrateQueryException)
        {
            return default;
        }
        catch (NotSupportedException)
        {
            return default;
        }
    }
}
