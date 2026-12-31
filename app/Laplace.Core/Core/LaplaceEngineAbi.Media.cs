using Laplace.Native;
using System.Runtime.InteropServices;
using System.Text;

namespace Laplace.Engine.Core;

public sealed record SubstrateMediaInfo(
    string MediaKind,
    string MimeType,
    string Codec,
    uint Width,
    uint Height,
    uint Channels,
    uint SampleRate,
    ulong FrameCount);

public sealed record SubstrateMediaBlob(SubstrateMediaInfo Info, byte[] Bytes);

public interface IMediaReader
{
    SubstrateMediaInfo? ProbeMedia(Hash128 id, CancellationToken ct);
    SubstrateMediaBlob? RealizeMedia(Hash128 id, long frameIndex, CancellationToken ct);
}

public static unsafe partial class LaplaceEngineAbi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMediaInfo
    {
        public int found;
        public uint width;
        public uint height;
        public uint channels;
        public uint sample_rate;
        public uint reserved;
        public ulong frame_count;
        public fixed byte mime_type[64];
        public fixed byte codec[32];

        public readonly SubstrateMediaInfo? ToManaged()
        {
            if (found <= 0) return null;
            string kind = found switch
            {
                1 => "image",
                2 => "audio",
                3 => "video",
                _ => "binary",
            };
            fixed (byte* pMime = mime_type)
            fixed (byte* pCodec = codec)
            {
                return new SubstrateMediaInfo(
                    kind,
                    ReadFixedUtf8(pMime, 64),
                    ReadFixedUtf8(pCodec, 32),
                    width,
                    height,
                    channels,
                    sample_rate,
                    frame_count);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMediaBlob
    {
        public NativeMediaInfo info;
        public byte* data;
        public nuint bytes;
    }

    internal static SubstrateMediaInfo? ProbeMedia(nint handle, Hash128 id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var lib = EnsureLoaded();
        if (!NativeLibrary.TryGetExport(lib, "lp_engine_probe_media", out var fnAddr))
            throw new EntryPointNotFoundException("Loaded laplace_engine_abi does not export lp_engine_probe_media.");

        var fn = (delegate* unmanaged[Cdecl]<nint, lp_id*, byte*, nint, nint, nint, NativeMediaInfo*, byte*, nuint, int>)fnAddr;
        lp_id nativeId = id.ToNative();
        NativeMediaInfo info = default;
        Span<byte> err = stackalloc byte[512];
        err.Clear();
        fixed (byte* pErr = err)
        {
            int rc = fn(handle, &nativeId, null, nint.Zero, nint.Zero, nint.Zero, &info, pErr, (nuint)err.Length);
            if (rc != 0)
            {
                string msg = ReadFixedUtf8(pErr, err.Length);
                throw new InvalidOperationException(string.IsNullOrEmpty(msg) ? $"lp_engine_probe_media failed ({rc})." : msg);
            }
        }
        return info.ToManaged();
    }

    internal static SubstrateMediaBlob? RealizeMedia(nint handle, Hash128 id, long frameIndex, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var lib = EnsureLoaded();
        if (!NativeLibrary.TryGetExport(lib, "lp_engine_realize_media", out var fnAddr)
            || !NativeLibrary.TryGetExport(lib, "lp_engine_media_free", out var freeAddr))
            throw new EntryPointNotFoundException("Loaded laplace_engine_abi does not export lp_engine_realize_media.");

        var fn = (delegate* unmanaged[Cdecl]<nint, lp_id*, long, byte*, nint, nint, nint, NativeMediaBlob*, byte*, nuint, int>)fnAddr;
        var freeFn = (delegate* unmanaged[Cdecl]<NativeMediaBlob*, void>)freeAddr;
        lp_id nativeId = id.ToNative();
        NativeMediaBlob blob = default;
        Span<byte> err = stackalloc byte[512];
        err.Clear();
        try
        {
            fixed (byte* pErr = err)
            {
                int rc = fn(handle, &nativeId, frameIndex, null, nint.Zero, nint.Zero, nint.Zero, &blob, pErr, (nuint)err.Length);
                if (rc != 0)
                {
                    string msg = ReadFixedUtf8(pErr, err.Length);
                    throw new InvalidOperationException(string.IsNullOrEmpty(msg) ? $"lp_engine_realize_media failed ({rc})." : msg);
                }
            }
            var info = blob.info.ToManaged();
            if (info is null || blob.data == null || blob.bytes == 0)
                return null;
            byte[] copy = new ReadOnlySpan<byte>(blob.data, checked((int)blob.bytes)).ToArray();
            return new SubstrateMediaBlob(info, copy);
        }
        finally
        {
            freeFn(&blob);
        }
    }
}
