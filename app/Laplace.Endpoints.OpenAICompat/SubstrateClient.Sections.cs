using Laplace.Api.Contracts;
using Laplace.Data;
using Laplace.Engine.Core;
using Snapshot = Laplace.Engine.Core.LaplaceEngineAbi.EntitySnapshot;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed partial class SubstrateClient
{
    internal T ReadSnapshot<T>(Func<Snapshot, T> read, CancellationToken ct)
    {
        if (_engineRuntime.Runtime is not IEntitySnapshotReader reader)
            throw new SubstrateUnavailableException(_engineRuntime.Unavailable ?? "Engine snapshot reader unavailable.");
        try { return reader.ReadSnapshot(read, ct); }
        catch (IOException ex) { throw new SubstrateUnavailableException("Engine projection failed.", ex); }
    }

    internal sealed record EntityHeader(string Label, bool Exists, short? Tier, string? Type,
        IReadOnlyList<ExplorePhysicalityRow> Physicalities);

    internal static EntityHeader Header(Snapshot view, Hash128 hash)
    {
        var id = hash.ToBytes();
        var detail = Facets(view, id);
        string hex = hash.ToHex();
        return new(detail is { } d ? PreferredDisplayLabel(d.Label, hex, d.Category) : IdentityDisplayLabel(hex),
            detail?.Present ?? false, detail?.Tier, detail?.Category, Physicalities(view, id));
    }

    private static NpgsqlSubstrateReads.EntityFacetDetailRow? Facets(Snapshot view, byte[] id) =>
        view.Read(EntitySection.EntityFacetsDetail, [id], static r => (NpgsqlSubstrateReads.EntityFacetDetailRow?)new NpgsqlSubstrateReads.EntityFacetDetailRow(
            r.GetBoolean(0), r.IsDBNull(1) ? null : r.GetInt16(1), r.GetInt64(2), r.Text(3), r.Text(4),
            r.Text(5), r.Text(6), r.Text(7), r.GetString(8), r.IsDBNull(9) ? null : r.GetInt64(9),
            r.IsDBNull(10) ? null : r.GetDouble(10), r.IsDBNull(11) ? null : r.GetDouble(11),
            r.IsDBNull(12) ? null : r.GetDouble(12), r.IsDBNull(13) ? null : r.GetDouble(13),
            r.IsDBNull(14) ? null : r.GetDouble(14), r.IsDBNull(15) ? null : r.GetInt32(15),
            r.IsDBNull(16) ? null : r.GetDouble(16), r.IsDBNull(17) ? null : r.GetDouble(17),
            r.IsDBNull(18) ? null : r.GetDouble(18), r.IsDBNull(19) ? null : r.GetInt64(19),
            r.IsDBNull(20) ? null : r.GetInt64(20), r.Text(21))).SingleOrDefault();

    private static long EvidenceCount(Snapshot view, byte[] id) =>
        view.Read(EntitySection.EvidenceCount, [id], static r => r.GetInt64(0)).Single();

    private static NpgsqlSubstrateReads.TrajectoryRow[] Trajectory(Snapshot view, byte[] id) =>
        view.Read(EntitySection.Trajectory, [id], static r => new NpgsqlSubstrateReads.TrajectoryRow(
            r.GetInt32(0), r.Hex(1), r.GetString(2), r.GetInt32(3), r.GetInt64(4),
            r.GetDouble(5), r.GetDouble(6), r.GetDouble(7), r.GetDouble(8),
            r.GetDouble(9), r.GetDouble(10), r.GetDouble(11), r.GetDouble(12), r.GetDouble(13)));

    private static NpgsqlSubstrateReads.ClaimSpiderRow[] Spiders(Snapshot view, byte[][] ids) =>
        view.Read(EntitySection.ClaimSpidersByClaims, ids, static r => new NpgsqlSubstrateReads.ClaimSpiderRow(
            r.Hex(0), r.Hex(1), r.GetString(2), r.GetDouble(3), r.GetDouble(4), r.GetDouble(5),
            r.IsDBNull(6) ? null : r.Hex(6), r.IsDBNull(7) ? null : r.GetInt32(7)));

    private static SalientFactRow[] SalientFacts(Snapshot view, byte[] id, int limit, bool filter) =>
        view.Read(EntitySection.SalientFacts, [id], static r => new SalientFactRow(
            r.GetString(0), r.GetString(1), r.GetDecimal(2), r.GetInt64(3)), limit, filter ? 1 : 0);

    private static IReadOnlyList<SalientFactRow> PreviewFacts(Snapshot view, byte[] id)
    {
        var meanings = SenseRows(view.Senses(Hash128.FromBytes(id)))
            .Where(s => IsReadableLexiconValue(s.SynsetLabel, null)).Take(3)
            .Select(s => new SalientFactRow("meaning", s.SynsetLabel, s.EffMu, s.Witnesses)).ToArray();
        return meanings.Length > 0 ? meanings : SalientFacts(view, id, 12, true)
            .Where(f => IsReadableLexiconValue(f.Type, null) && IsReadableLexiconValue(f.Fact, null)).Take(3).ToArray();
    }

    internal static EntityRecordResponse Record(Snapshot view, string hex, byte[] id) =>
        view.Read(EntitySection.EntityRecord, [id], r => new EntityRecordResponse("entity.record", hex,
            r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3))).SingleOrDefault()
        ?? new EntityRecordResponse("entity.record", hex, 0, 0, 0, 0);
}
