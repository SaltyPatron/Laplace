using System.Runtime.InteropServices;
using Laplace.Native;

namespace Laplace.Engine.Core;

public sealed record FileAdmission(string Root, string Path, string? Witness = null,
    string? TrustClass = null, string? Lineage = null, string? DeclaredSource = null);

public sealed record PublishedFile(Hash128 File, Hash128 Witness, ulong Bytes,
    ulong Entities, ulong Paths, ulong Attestations);

public interface IEnginePublisher
{
    Task<PublishedFile> PublishAsync(FileAdmission file, CancellationToken ct);
    Task ForgetAsync(Hash128 trunk, CancellationToken ct);
}

public static unsafe partial class LaplaceEngineAbi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePublication
    {
        public lp_id file, witness;
        public ulong bytes, entities, paths, attestations;
    }

    private static void CheckOperation(int status, byte* error, CancellationToken ct)
    {
        // A cancellation arriving after commit must not turn success into a retry.
        if (status == 0) return;
        ct.ThrowIfCancellationRequested();
        throw new InvalidOperationException(ReadFixedUtf8(error, 512));
    }

    internal static PublishedFile Publish(nint handle, FileAdmission request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var call = (delegate* unmanaged[Cdecl]<nint, byte*, byte*, byte*, byte*, byte*, byte*, NativePublication*,
            delegate* unmanaged[Cdecl]<nint, int>, nint, byte*, nuint, int>)
            NativeLibrary.GetExport(EnsureLoaded(), "lp_engine_witness_file");
        var token = GCHandle.Alloc(ct);
        try
        {
            NativePublication result = default;
            byte* error = stackalloc byte[512];
            fixed (byte* root = NativeStringArgument(request.Root), path = NativeStringArgument(request.Path),
                name = NativeStringArgument(request.Witness), trust = NativeStringArgument(request.TrustClass),
                lineage = NativeStringArgument(request.Lineage), source = NativeStringArgument(request.DeclaredSource))
                CheckOperation(call(handle, root, path, name, trust, lineage, source, &result, &IsCancelled,
                    GCHandle.ToIntPtr(token), error, 512), error, ct);
            return new(Hash128.FromNative(result.file), Hash128.FromNative(result.witness), result.bytes,
                result.entities, result.paths, result.attestations);
        }
        finally { token.Free(); }
    }

    internal static void Forget(nint handle, Hash128 trunk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var call = (delegate* unmanaged[Cdecl]<nint, lp_id*, delegate* unmanaged[Cdecl]<nint, int>,
            nint, byte*, nuint, int>)NativeLibrary.GetExport(EnsureLoaded(), "lp_engine_forget_trunk");
        var token = GCHandle.Alloc(ct);
        try
        {
            lp_id id = trunk.ToNative();
            byte* error = stackalloc byte[512];
            CheckOperation(call(handle, &id, &IsCancelled, GCHandle.ToIntPtr(token), error, 512), error, ct);
        }
        finally { token.Free(); }
    }

    internal static string FirmwareInfo(nint handle, string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var call = (delegate* unmanaged[Cdecl]<nint, byte*, byte**, nuint*, delegate* unmanaged[Cdecl]<nint, int>,
            nint, byte*, nuint, int>)NativeLibrary.GetExport(EnsureLoaded(), "lp_engine_firmware_info");
        var free = (delegate* unmanaged[Cdecl]<byte*, void>)NativeLibrary.GetExport(EnsureLoaded(), "lp_engine_description_free");
        var token = GCHandle.Alloc(ct);
        byte* report = null;
        try
        {
            nuint size = 0;
            byte* error = stackalloc byte[512];
            fixed (byte* file = NativeStringArgument(path))
                CheckOperation(call(handle, file, &report, &size, &IsCancelled, GCHandle.ToIntPtr(token), error, 512), error, ct);
            return CodeText(report, size);
        }
        finally { free(report); token.Free(); }
    }
}
