using Laplace.Native;
using System.Runtime.InteropServices;
using System.Text;

namespace Laplace.Engine.Core;

public sealed record HighwayEntry(string Division, string Description, string? Bank, uint Slots,
    uint? Slot, Hash128? Entity, string? Identifier);
public readonly record struct OccurrenceWeight(Hash128 Id, long Df, long Total, double InfoBits, double SpanLift,
    double LossContrast, double Salience, int Ordinal, short Tier);
public readonly record struct DocumentRank(int Index, int Shared, double Coverage, double? Frechet, ulong Bytes, double Score);

public interface IEngineRanking
{
    OccurrenceWeight[] Salience(Hash128[] ids, string? snapshot, CancellationToken ct);
    DocumentRank[] Rerank(string query, IReadOnlyList<string> documents, int limit, string? snapshot, CancellationToken ct);
}

public static unsafe partial class LaplaceEngineAbi
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeDivision
    {
        public nint name, description, bank, identifier;
        public lp_id entity;
        public uint slots, slot;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeSalience
    {
        public lp_id id;
        public long df, total;
        public double infoBits, spanLift, lossContrast, salience;
        public int ordinal;
        public short tier;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeDocument { public byte* text; public nuint bytes; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRankQuery { public NativeDocument query; public NativeDocument* documents; public int count, limit; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRank { public int index, shared; public double coverage, frechet; public ulong bytes; }

    public static HighwayEntry[] HighwayDivisions(string? name, int limit, int offset)
    {
        var read = (delegate* unmanaged[Cdecl]<byte*, int, int, NativeDivision**, int*, byte*, nuint, int>)
            NativeLibrary.GetExport(EnsureLoaded(), "lp_engine_highway_divisions");
        var release = (delegate* unmanaged[Cdecl]<NativeDivision*, int, void>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_highway_divisions_free");
        NativeDivision* rows = null;
        byte* error = stackalloc byte[512];
        int count = 0;
        try
        {
            fixed (byte* key = NativeStringArgument(name))
                if (read(key, limit, offset, &rows, &count, error, 512) != 0)
                    throw new InvalidDataException(ReadFixedUtf8(error, 512));
            if (count < 0 || count > limit || (count != 0 && rows == null))
                throw new InvalidDataException("Invalid Highway page.");
            var entries = new HighwayEntry[count];
            for (int i = 0; i < count; i++)
            {
                var row = rows[i];
                bool summary = row.slot == uint.MaxValue;
                entries[i] = new(Marshal.PtrToStringUTF8(row.name) ?? throw new InvalidDataException("Missing division."),
                    Marshal.PtrToStringUTF8(row.description) ?? "", Marshal.PtrToStringUTF8(row.bank),
                    row.slots, summary ? null : row.slot, summary ? null : Hash128.FromNative(row.entity),
                    Marshal.PtrToStringUTF8(row.identifier));
            }
            return entries;
        }
        finally { release(rows, count); }
    }

    internal static OccurrenceWeight[] Salience(nint handle, Hash128[] ids, string? snapshot, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        fixed (lp_id* keys = OptionalKeys(ids))
        {
            NativeAttribution request = new() { claims = keys, count = ids.Length };
            return ReadProjection<NativeSalience, OccurrenceWeight>(handle, "lp_engine_salience",
                "lp_engine_salience_free", &request, snapshot, ct, static x => new(Hash128.FromNative(x.id),
                    x.df, x.total, x.infoBits, x.spanLift, x.lossContrast, x.salience, x.ordinal, x.tier));
        }
    }

    internal static DocumentRank[] Rerank(nint handle, string query, IReadOnlyList<string> documents, int limit,
        string? snapshot, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(query);
        ArgumentNullException.ThrowIfNull(documents);
        if (limit <= 0 || limit > documents.Count) throw new ArgumentOutOfRangeException(nameof(limit));
        var encoding = new UTF8Encoding(false, true);
        int queryBytes = encoding.GetByteCount(query);
        int length = queryBytes;
        string[] input = documents.ToArray();
        foreach (string document in input)
        {
            ct.ThrowIfCancellationRequested();
            length = checked(length + encoding.GetByteCount(document));
        }
        byte[] buffer = GC.AllocateUninitializedArray<byte>(length);
        fixed (byte* text = buffer)
        fixed (NativeDocument* items = new NativeDocument[input.Length])
        {
            int at = encoding.GetBytes(query, buffer);
            for (int i = 0; i < input.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                int bytes = encoding.GetBytes(input[i], buffer.AsSpan(at));
                items[i] = new() { text = text + at, bytes = (nuint)bytes };
                at += bytes;
            }
            NativeRankQuery request = new()
            {
                query = new() { text = text, bytes = (nuint)queryBytes },
                documents = items, count = input.Length, limit = limit
            };
            var score = (delegate* unmanaged[Cdecl]<double, double, double>)
                NativeLibrary.GetExport(EnsureLoaded(), "lp_engine_rank_score");
            return ReadProjection<NativeRank, DocumentRank>(handle, "lp_engine_rerank",
                "lp_engine_rerank_free", &request, snapshot, ct, x =>
                    new(x.index, x.shared, x.coverage, double.IsFinite(x.frechet) ? x.frechet : null, x.bytes, score(x.coverage, x.frechet)));
        }
    }
}
