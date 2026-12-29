using Laplace.Native;
using System.Runtime.InteropServices;
using System.Text;

namespace Laplace.Engine.Core;

public sealed record EntityPath(Hash128 Entity, int Ordinal, short Tier, DecodedPathVertex[] Vertices)
{
    public string[] OrderedParts()
    {
        var parts = new string[Vertices.Sum(v => v.Run)];
        int start = 0;
        foreach (var v in Vertices)
        {
            Array.Fill(parts, v.ChildId.ToHex(), start, v.Run);
            start += v.Run;
        }
        return parts;
    }
}

public interface IRecordReader
{
    EntityPath[] ReadPaths(Hash128[] ids, string? snapshot, CancellationToken ct);
    EvidenceLabel[] Realize(Hash128[] ids, string? snapshot, CancellationToken ct);
}

public static unsafe partial class LaplaceEngineAbi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RecordQuery
    {
        public lp_id* ids;
        public int count, text;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRecord
    {
        public lp_id id;
        public byte* data;
        public nuint bytes;
        public int ordinal, tier;
        public readonly ReadOnlySpan<byte> Payload => new(data, checked((int)bytes));
    }

    private static T[] Records<T>(nint handle, Hash128[] ids, bool text, string? snapshot,
        CancellationToken ct, Func<NativeRecord, T> convert)
    {
        ct.ThrowIfCancellationRequested();
        if (ids.Length == 0) return [];
        fixed (lp_id* keys = OptionalKeys(ids))
        {
            RecordQuery query = new() { ids = keys, count = ids.Length, text = text ? 1 : 0 };
            return ReadProjection<NativeRecord, T>(handle, "lp_engine_records", "lp_engine_records_free",
                &query, snapshot, ct, convert);
        }
    }

    internal static EntityPath[] ReadPaths(nint handle, Hash128[] ids, string? snapshot, CancellationToken ct) =>
        Records(handle, ids, false, snapshot, ct, static row => new EntityPath(Hash128.FromNative(row.id),
            row.ordinal, checked((short)row.tier), PathDecoder.DecodeVertices(row.Payload)));

    internal static EvidenceLabel[] Realize(nint handle, Hash128[] ids, string? snapshot, CancellationToken ct) =>
        Records(handle, ids, true, snapshot, ct, static row =>
            new EvidenceLabel(Hash128.FromNative(row.id), Encoding.UTF8.GetString(row.Payload)));
}
