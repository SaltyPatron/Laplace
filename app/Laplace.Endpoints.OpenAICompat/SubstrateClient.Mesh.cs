using Laplace.Api.Contracts;
using Laplace.Data;
using Laplace.Engine.Core;

namespace Laplace.Endpoints.OpenAICompat;

/// <summary>
/// Mesh and taxonomy reads over structural.mesh_position() and taxonomy.tree(). Selection,
/// rooting, and ranking run in the extension, shared with every other interface; this
/// only splits the dir-tagged rows into the response shape.
/// </summary>
internal sealed partial class SubstrateClient
{
    public Task<MeshResponse?> MeshAsync(string idHex, int relationLimit, int memberLimit, CancellationToken ct) =>
        Task.Run(() => ReadSnapshot(view => Mesh(view, idHex, relationLimit, memberLimit), ct), ct);

    internal static MeshResponse? Mesh(LaplaceEngineAbi.EntitySnapshot view, string idHex, int relationLimit, int memberLimit)
    {
        if (TryParseIdHex(idHex) is not { } id) return null;
        var rows = view.Read(EntitySection.MeshPosition, [id], static r =>
            new NpgsqlSubstrateReads.MeshPositionRow(r.GetString(0), r.Hex(1), r.Text(2) ?? "",
                r.Text(3) ?? "", r.Text(4), r.IsDBNull(5) ? null : r.GetDecimal(5), r.IsDBNull(6) ? 0 : r.GetInt64(6)),
            Math.Max(0, relationLimit), Math.Max(0, memberLimit));

        var self = rows.FirstOrDefault(r => r.Dir == "self");
        static MeshLink Link(NpgsqlSubstrateReads.MeshPositionRow r) =>
            new(r.IdHex, r.Label, r.Relation, r.HubType, r.EffMu, r.Witnesses);

        return new MeshResponse("mesh", idHex.ToLowerInvariant(),
            self.Label is { Length: > 0 } ? self.Label : idHex,
            self.HubType,
            [.. rows.Where(r => r.Dir == "up").Select(Link)],
            [.. rows.Where(r => r.Dir == "down").Select(Link)]);
    }

    public async Task<TaxonomyResponse?> TaxonomyAsync(
        string idHex, int depth, int childLimit, CancellationToken ct)
    {
        if (TryParseIdHex(idHex) is not { } id) return null;

        var rows = await NpgsqlSubstrateReads.TaxonomyTreeAsync(
            _dataSource, id, depth, childLimit, ct, TranslateSubstrateError);

        var self = rows.FirstOrDefault(r => r.Dir == "self");
        if (self.IdHex is null) return null;

        static TaxonomyNode Node(NpgsqlSubstrateReads.TaxonomyTreeRow r) => new(r.IdHex, r.Label, r.EffMu);

        return new TaxonomyResponse("taxonomy", self.IdHex, self.Label,
            [.. rows.Where(r => r.Dir == "up").Select(Node)],
            [.. rows.Where(r => r.Dir is "down" or "child").Select(Node)]);
    }
}
