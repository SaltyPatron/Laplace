using Laplace.Native;
using System.Runtime.InteropServices;

namespace Laplace.Engine.Core;

public sealed record PeerQuery(Hash128 Seed, int Limit, int PathBudget, int PreviewBytes);
public sealed record EntityQuery(WebQuery Web, int Vertices, int Peers, int PathBudget, int PreviewBytes);
public sealed record PeerEvidence(EvidenceLabel Peer, long Paths, double Salience);
public sealed record PeerPage(PeerEvidence[] Peers, long Examined, long Total, long Clipped, bool Truncated);
public sealed record PhysicalVertex(EvidenceLabel Child, uint Run, uint Said);
public sealed record EntityStanding(double Rating, double Deviation, double Volatility, long Matches);
public sealed record EntityProjection(EvidenceLabel Entity, short Tier, ulong Mask, long Hilbert, double X, double Y,
    double Z, double M, EntityStanding? Standing, TrajectoryMask? PathMask, long VertexTotal, PhysicalVertex[] Vertices,
    PeerPage? Peers, EvidenceEdge[] Edges);

public interface IEntitySnapshotReader
{
    T ReadSnapshot<T>(Func<LaplaceEngineAbi.EntitySnapshot, T> read, CancellationToken ct);
}

public interface IEntityReader
{
    PeerPage Cooccurrence(PeerQuery query, string? snapshot, CancellationToken ct);
    EntityProjection? ExploreEntity(EntityQuery query, string? snapshot, CancellationToken ct);
}

public static unsafe partial class LaplaceEngineAbi
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePeerQuery
    {
        public lp_id seed;
        public int limit, pathBudget, previewBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePeer
    {
        public NativeLabel peer;
        public double salience;
        public long paths, examined, total, clipped;
        public int truncated;
        public readonly PeerEvidence? Read() => peer.Read() is { } label ? new(label, paths, salience) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeEntityQuery
    {
        public NativeWeb web;
        public int vertices, peers, pathBudget, previewBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeVertex
    {
        public NativeLabel child;
        public uint run, said;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeEntity
    {
        public NativeLabel entity;
        public TrajectoryMask pathMask;
        public ulong mask;
        public long hilbert, matches, vertexTotal;
        public double x, y, z, m, rating, deviation, volatility;
        public NativeVertex* vertices;
        public NativePeer* peers;
        public NativeEdge* edges;
        public int nvertices, npeers, nedges;
        public short tier, hasStanding;
    }

    private readonly record struct PeerRow(PeerEvidence? Peer, long Examined, long Total, long Clipped, bool Truncated)
    {
        public PeerRow(NativePeer item) : this(item.Read(), item.examined, item.total, item.clipped, item.truncated != 0) { }
    }

    private static PeerPage PeerResult(PeerRow[] rows)
    {
        if (rows.Length == 0) throw new InvalidDataException("Missing peer scope.");
        var scope = rows[0];
        PeerEvidence[] peers = scope.Peer == null && rows.Length == 1 ? [] :
            Array.ConvertAll(rows, row => row.Peer ?? throw new InvalidDataException("Missing peer identity."));
        return new(peers, scope.Examined, scope.Total, scope.Clipped, scope.Truncated);
    }

    internal static PeerPage Cooccurrence(nint handle, PeerQuery query, string? snapshot, CancellationToken ct)
    {
        NativePeerQuery request = new() { seed = query.Seed.ToNative(), limit = query.Limit,
            pathBudget = query.PathBudget, previewBytes = query.PreviewBytes };
        return PeerResult(ReadProjection<NativePeer, PeerRow>(handle, "lp_engine_cooccurrence", "lp_engine_peers_free",
            &request, snapshot, ct, static p => new(p)));
    }

    private static EntityProjection ProjectEntity(NativeEntity e, CancellationToken ct)
    {
        var vertices = new PhysicalVertex[e.nvertices];
        for (int i = 0; i < vertices.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            NativeVertex v = e.vertices[i];
            vertices[i] = new(v.child.Read() ?? throw new InvalidDataException("Missing child."), v.run, v.said);
        }
        var rows = new PeerRow[e.npeers];
        for (int i = 0; i < rows.Length; i++) rows[i] = new(e.peers[i]);
        var edges = new EvidenceEdge[e.nedges];
        for (int i = 0; i < edges.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            edges[i] = e.edges[i].Read();
        }
        return new(e.entity.Read() ?? throw new InvalidDataException("Missing entity."), e.tier, e.mask,
            e.hilbert, e.x, e.y, e.z, e.m, e.hasStanding == 0 ? null :
            new(e.rating, e.deviation, e.volatility, e.matches), e.vertexTotal == 0 ? null : e.pathMask,
            e.vertexTotal, vertices, rows.Length == 0 ? null : PeerResult(rows), edges);
    }

    internal static EntityProjection? ExploreEntity(nint handle, EntityQuery q, string? snapshot, CancellationToken ct)
    {
        NativeEntityQuery request = new() { web = NativeWebQuery(q.Web), vertices = q.Vertices, peers = q.Peers,
            pathBudget = q.PathBudget, previewBytes = q.PreviewBytes };
        return ReadProjection<NativeEntity, EntityProjection>(handle, "lp_engine_explore_entity", "lp_engine_entities_free",
            &request, snapshot, ct, e => ProjectEntity(e, ct)).SingleOrDefault();
    }
}
