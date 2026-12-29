using Npgsql;
using Laplace.Engine.Core;
namespace Laplace.Data.Writer;

// Scope is supplied by the host after resolving the principal, never by the manuscript.
public sealed record WriterRuntime(Func<CancellationToken, ValueTask<NpgsqlConnection>> Open,
    string? Engine, string? Recipes, string? Manifest, string? IsoNames, string? ConnInfo)
{
    public string? Scope { get; set; }
    public Func<IEditionReader>? Editions { get; init; }
    public Func<IClaimSubjectReader>? Subjects { get; init; }

    internal IEditionReader Reader => Editions?.Invoke() ?? throw new IOException("The native edition reader is unavailable.");

    // Keep selection, path access and display on the caller's snapshot. A repeated
    // child needs one label lookup but still appears in every ordered position.
    internal async Task<Dictionary<Hash128, string[]>> ComponentsAsync(IEnumerable<Hash128> source,
        bool firstOnly, NpgsqlConnection db, CancellationToken ct)
    {
        var keys = source.Distinct().ToArray();
        if (keys.Length == 0) return [];
        var reader = Reader;
        var snapshot = await NpgsqlSubstrateReads.ExportSnapshotAsync(db, ct);
        return await Task.Run(() =>
        {
            var paths = reader.ReadPaths(keys, snapshot, ct);
            var parts = new Dictionary<Hash128, Hash128[]>();
            foreach (var path in paths)
            {
                ct.ThrowIfCancellationRequested();
                if (path.Vertices.Length == 0) continue;
                Hash128[] ids = firstOnly ? [path.Vertices[0].ChildId]
                    : path.Vertices.SelectMany(v => Enumerable.Repeat(v.ChildId, v.Run)).ToArray();
                if (parts.TryGetValue(path.Entity, out var prior) && !prior.SequenceEqual(ids))
                    throw new InvalidDataException("Conflicting trajectory compositions.");
                parts[path.Entity] = ids;
            }
            var labels = reader.Realize(parts.Values.SelectMany(x => x).Distinct().ToArray(), snapshot, ct)
                .ToDictionary(label => label.Id, label => label.Text);
            return parts.ToDictionary(pair => pair.Key, pair => Array.ConvertAll(pair.Value, id => labels[id]));
        }, ct);
    }
}
