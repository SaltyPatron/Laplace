using System.Buffers.Binary;
using Laplace.Native;

namespace Laplace.Engine.Core;

public readonly record struct DecodedPathVertex(Hash128 ChildId, int Run, long StoredFlags);

/// <summary>
/// Client-side EWKB path decoding backed by <c>Laplace-Native</c> (<c>lp_path_of</c> / <c>lp_path_decode</c>),
/// avoiding per-vertex <c>ST_DumpPoints</c> / <c>laplace_vertex_ids</c> round-trips inside PostgreSQL.
/// </summary>
public static class PathDecoder
{
    public static unsafe DecodedPathVertex[] DecodeVertices(ReadOnlySpan<byte> ewkb)
    {
        if (ewkb.IsEmpty)
            return Array.Empty<DecodedPathVertex>();

        fixed (byte* raw = ewkb)
        {
            lp_path path = LaplaceNative.lp_path_of(raw, (nuint)ewkb.Length);
            if (path.v == null || path.n == 0)
                return Array.Empty<DecodedPathVertex>();

            int count = checked((int)path.n);
            var native = new lp_vertex[count];
            nuint decoded;
            fixed (lp_vertex* dst = native)
            {
                decoded = LaplaceNative.lp_path_decode(path, dst, path.n);
            }

            int n = checked((int)decoded);
            var result = new DecodedPathVertex[n];
            for (int i = 0; i < n; i++)
            {
                // M coordinate is the 4th little-endian IEEE-754 double in each 32-byte XYZM vertex.
                double m = BinaryPrimitives.ReadDoubleLittleEndian(
                    new ReadOnlySpan<byte>(path.v + (i * 32) + 24, sizeof(double)));
                int run = native[i].run > 0 ? checked((int)native[i].run) : 1;
                result[i] = new DecodedPathVertex(Hash128.FromNative(native[i].id), run, (long)m);
            }
            return result;
        }
    }
}
