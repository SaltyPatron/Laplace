using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Laplace.Native;

namespace Laplace.Engine.Core;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct TrajectoryMask(ulong Word0, ulong Word1, ulong Word2, ulong Word3);

public sealed record NameQuery(Hash128? Root, Hash128[] Variants, Hash128[] Members,
    bool Discover, int Limit, int Offset, int Capacity, short[]? Tiers = null,
    int[]? EntityBits = null, TrajectoryMask? Required = null, (long Lo, long Hi)? Hilbert = null);

public sealed record NameHit(Hash128 Id, Hash128 Matched, short Tier, string MatchKind,
    ulong? EntityMask, TrajectoryMask? PathMask, double? Rating, double? Deviation,
    double? Volatility, double? Confidence, long Matches, long Total, bool Truncated, string Text);

public sealed record NamePage(NameHit[] Hits, long Total, bool Truncated);

public sealed record NameKeys(Hash128 Root, Hash128[] Variants, Hash128[] Members);

public interface INameReader
{
    NameKeys ResolveNameKeys(string query, bool discover);
    NamePage Names(NameQuery query, CancellationToken cancellationToken);
}

public static unsafe partial class LaplaceEngineAbi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeNameQuery
    {
        public lp_id* root, variants, members;
        public short* tiers;
        public int* bits;
        public TrajectoryMask* required;
        public long* hilbert;
        public int nvariants, nmembers, ntiers, nbits, discover, limit, offset, capacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeName
    {
        public lp_id id, matched;
        public ulong entityMask;
        public TrajectoryMask pathMask;
        public double rating, deviation, volatility, confidence;
        public long matches, total;
        public byte* text;
        public nuint length;
        public short tier, kind;
        public byte hasEntityMask, hasPath, hasStanding, truncated;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeNameKeys
    {
        public lp_id root;
        public lp_id* variants, members;
        public int nvariants, nmembers;
    }

    internal static NameKeys ResolveNameKeys(string query, bool discover)
    {
        ArgumentException.ThrowIfNullOrEmpty(query);
        EnsureLoaded();
        var resolve = (delegate* unmanaged[Cdecl]<byte*, nuint, int, NativeNameKeys*, byte*, nuint, int>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_name_keys");
        var release = (delegate* unmanaged[Cdecl]<NativeNameKeys*, void>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_name_keys_free");
        static Hash128[] Copy(lp_id* keys, int n)
        {
            if (n < 0 || (n > 0 && keys == null)) throw new InvalidDataException("Invalid name key batch.");
            var ids = new Hash128[n];
            for (int i = 0; i < n; i++) ids[i] = Hash128.FromNative(keys[i]);
            return ids;
        }
        var bytes = new UTF8Encoding(false, true).GetBytes(query);
        byte* error = stackalloc byte[512];
        NativeNameKeys keys = default;
        try
        {
            fixed (byte* ptr = bytes)
            {
                if (resolve(ptr, (nuint)bytes.Length, discover ? 1 : 0, &keys, error, 512) != 0)
                    throw new InvalidOperationException(ReadFixedUtf8(error, 512));
            }
            return new(Hash128.FromNative(keys.root), Copy(keys.variants, keys.nvariants),
                Copy(keys.members, keys.nmembers));
        }
        finally { release(&keys); }
    }

    private static string NameMatch(short kind) => kind switch
    {
        0 => "exact", 1 => "case_variant", 2 => "prefix", 3 => "constituent",
        4 => "member", 5 => "mask", 6 => "standing", 7 => "entity",
        _ => throw new InvalidDataException($"Unknown name match kind {kind}.")
    };

    internal static NamePage Names(nint handle, NameQuery q, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(q);
        ArgumentOutOfRangeException.ThrowIfNegative(q.Limit);
        ArgumentOutOfRangeException.ThrowIfNegative(q.Offset);
        ArgumentOutOfRangeException.ThrowIfNegative(q.Capacity);
        if (!q.Discover) ArgumentOutOfRangeException.ThrowIfZero(q.Capacity);
        ct.ThrowIfCancellationRequested();
        EnsureLoaded();
        var select = (delegate* unmanaged[Cdecl]<nint, NativeNameQuery*, LpEngineAuthorityScope*,
            delegate* unmanaged[Cdecl]<nint, int>, nint, NativeName**, int*, long*, byte*, nuint, int>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_names");
        var release = (delegate* unmanaged[Cdecl]<NativeName*, int, void>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_names_free");
        var root = q.Root.GetValueOrDefault().ToNative();
        var required = q.Required.GetValueOrDefault();
        long* bounds = stackalloc long[] { q.Hilbert.GetValueOrDefault().Lo, q.Hilbert.GetValueOrDefault().Hi };
        NativeName* page = null;
        int count = 0;
        long total = 0;
        byte* error = stackalloc byte[512];
        var token = GCHandle.Alloc(ct);
        try
        {
            fixed (lp_id* variants = Array.ConvertAll(q.Variants, id => id.ToNative()))
            fixed (lp_id* members = Array.ConvertAll(q.Members, id => id.ToNative()))
            fixed (short* tiers = q.Tiers)
            fixed (int* bits = q.EntityBits)
            {
                // Pin an explicit empty filter separately from SQL NULL.
                short noTier = 0;
                int noBit = 0;
                var query = new NativeNameQuery
                {
                    root = q.Root.HasValue ? &root : null,
                    variants = variants, nvariants = q.Variants.Length,
                    members = members, nmembers = q.Members.Length,
                    tiers = q.Tiers is { Length: 0 } ? &noTier : tiers, ntiers = q.Tiers?.Length ?? 0,
                    bits = q.EntityBits is { Length: 0 } ? &noBit : bits, nbits = q.EntityBits?.Length ?? 0,
                    required = q.Required.HasValue ? &required : null,
                    hilbert = q.Hilbert.HasValue ? bounds : null,
                    discover = q.Discover ? 1 : 0, limit = q.Limit, offset = q.Offset, capacity = q.Capacity
                };
                int rc = select(handle, &query, null, &IsCancelled, GCHandle.ToIntPtr(token),
                    &page, &count, &total, error, 512);
                ct.ThrowIfCancellationRequested();
                if (rc != 0) throw new IOException(ReadFixedUtf8(error, 512));
            }
            long available = q.Capacity > 0 ? Math.Min(total, q.Capacity) : total;
            long expected = Math.Min(q.Limit, Math.Max(0L, available - q.Offset));
            if (total < 0 || count != expected || (count > 0 && page == null))
                throw new InvalidDataException("Invalid name page.");
            var result = new NameHit[count];
            for (int i = 0; i < count; i++)
            {
                ref readonly var row = ref page[i];
                if (row.text == null || row.hasStanding > 1 || row.hasPath > 1 || row.hasEntityMask > 1 ||
                    row.truncated > 1 || row.tier < 0 || row.total < (long)q.Offset + count ||
                    row.total != total || (row.truncated != 0) != (q.Capacity > 0 && total > q.Capacity))
                    throw new InvalidDataException("Invalid name row.");
                bool rated = row.hasStanding != 0;
                result[i] = new(Hash128.FromNative(row.id), Hash128.FromNative(row.matched), row.tier,
                    NameMatch(row.kind), row.hasEntityMask != 0 ? row.entityMask : null,
                    row.hasPath != 0 ? row.pathMask : null, rated ? row.rating : null,
                    rated ? row.deviation : null, rated ? row.volatility : null,
                    rated ? row.confidence : null, row.matches, row.total, row.truncated != 0,
                    Encoding.UTF8.GetString(row.text, checked((int)row.length)));
            }
            return new(result, total, q.Capacity > 0 && total > q.Capacity);
        }
        finally
        {
            token.Free();
            if (page != null) release(page, count);
        }
    }
}
