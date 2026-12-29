using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Laplace.Native;

namespace Laplace.Engine.Core;

public sealed record FieldEvidence(
    int Round, int Occurrence, byte[]? Source, string? SourceLabel, byte[] Target, string TargetLabel,
    short Route, byte[]? Claim, byte[]? Relation, string? RelationLabel,
    double? Rating, double? Deviation, double? Volatility, long? Matches, long? Witnesses,
    short Tier, double? Distance, bool? Outbound, int[] Origins, int[] Targets, byte[][] Bindings);

public interface IFieldReader
{
    FieldEvidence[] ReadField(Hash128[] seeds, int? keep, int rounds, int nearest,
        string? language, string? snapshot, CancellationToken ct);
}

public static unsafe partial class LaplaceEngineAbi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeField
    {
        public lp_id source, target, claim, relation;
        public byte* sourceLabel, targetLabel, relationLabel;
        public nuint sourceBytes, targetBytes, relationBytes;
        public double rating, deviation, volatility, distance;
        public long matches, witnesses;
        public int* origins, targets;
        public lp_id* bindings;
        public int round, occurrence, norigins, ntargets, nbindings;
        public short route, tier;
        public byte hasSource, hasClaim, hasRelation, rated, hasDistance, hasDirection, outbound;
    }

    internal static FieldEvidence[] ReadField(nint handle, Hash128[] seeds, int? keep, int rounds,
        int nearest, string? language, string? snapshot, CancellationToken ct, bool shared = false)
    {
        ArgumentNullException.ThrowIfNull(seeds);
        if (keep is <= 0) throw new ArgumentOutOfRangeException(nameof(keep));
        if (language?.Contains('\0') == true || snapshot?.Contains('\0') == true)
            throw new ArgumentException("Invalid embedded NUL in response field arguments.");
        ct.ThrowIfCancellationRequested();
        EnsureLoaded();
        if (shared && (rounds != 1 || nearest != 0)) throw new ArgumentException("Shared targets require direct strands.");
        var export = NativeLibrary.GetExport(Handle.Value, shared ? "lp_engine_shared_targets" : "lp_engine_response_field");
        var release = (delegate* unmanaged[Cdecl]<NativeField*, int, void>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_response_field_free");
        NativeField* page = null;
        int count = 0;
        byte* error = stackalloc byte[512];
        var token = GCHandle.Alloc(ct);
        try
        {
            fixed (lp_id* ids = Array.ConvertAll(seeds, id => id.ToNative()))
            fixed (byte* lang = language is null ? null : Encoding.UTF8.GetBytes(language + "\0"))
            fixed (byte* snap = snapshot is null ? null : Encoding.UTF8.GetBytes(snapshot + "\0"))
            {
                int rc;
                if (shared)
                {
                    var read = (delegate* unmanaged[Cdecl]<nint, lp_id*, int, int, byte*, byte*,
                        LpEngineAuthorityScope*, delegate* unmanaged[Cdecl]<nint, int>, nint, NativeField**, int*, byte*, nuint, int>)export;
                    rc = read(handle, ids, seeds.Length, keep ?? -1, lang, snap,
                        null, &IsCancelled, GCHandle.ToIntPtr(token), &page, &count, error, 512);
                }
                else
                {
                    var read = (delegate* unmanaged[Cdecl]<nint, lp_id*, int, int, int, int, byte*, byte*,
                        LpEngineAuthorityScope*, delegate* unmanaged[Cdecl]<nint, int>, nint, NativeField**, int*, byte*, nuint, int>)export;
                    rc = read(handle, ids, seeds.Length, keep ?? -1, rounds, nearest, lang, snap,
                        null, &IsCancelled, GCHandle.ToIntPtr(token), &page, &count, error, 512);
                }
                ct.ThrowIfCancellationRequested();
                if (rc != 0) throw new IOException(ReadFixedUtf8(error, 512));
            }
            if (count < 0 || (page == null && count != 0)) throw new InvalidDataException("Invalid response field.");
            static string? Label(byte* value, nuint length) =>
                value == null ? null : Encoding.UTF8.GetString(value, checked((int)length));
            static byte[] Bytes(lp_id value) => Hash128.FromNative(value).ToBytes();
            var result = new FieldEvidence[count];
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var row = page[i];
                var bindings = new byte[row.nbindings][];
                for (int j = 0; j < bindings.Length; j++) bindings[j] = Bytes(row.bindings[j]);
                bool rated = row.rated != 0;
                result[i] = new(row.round, row.occurrence, row.hasSource != 0 ? Bytes(row.source) : null,
                    Label(row.sourceLabel, row.sourceBytes), Bytes(row.target),
                    Label(row.targetLabel, row.targetBytes) ?? throw new InvalidDataException("Missing field label."),
                    row.route, row.hasClaim != 0 ? Bytes(row.claim) : null,
                    row.hasRelation != 0 ? Bytes(row.relation) : null, Label(row.relationLabel, row.relationBytes),
                    rated ? row.rating : null, rated ? row.deviation : null, rated ? row.volatility : null,
                    rated ? row.matches : null, rated ? row.witnesses : null, row.tier,
                    row.hasDistance != 0 ? row.distance : null, row.hasDirection != 0 ? row.outbound != 0 : null,
                    new ReadOnlySpan<int>(row.origins, row.norigins).ToArray(),
                    new ReadOnlySpan<int>(row.targets, row.ntargets).ToArray(), bindings);
            }
            return result;
        }
        finally
        {
            token.Free();
            release(page, count);
        }
    }
}
