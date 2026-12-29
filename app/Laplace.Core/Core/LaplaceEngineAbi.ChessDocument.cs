using System.Runtime.InteropServices;
using System.Text.Json;

namespace Laplace.Engine.Core;

public readonly record struct ChessDocument(int Status, JsonElement Body);

public interface IChessDocumentReader
{
    ChessDocument ReadChess(string operation, byte[] input, CancellationToken cancellationToken);
}

public static unsafe partial class LaplaceEngineAbi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeChessDocument
    {
        public byte* Json;
        public nuint Length;
        public int Status;
    }

    internal static ChessDocument ReadChess(nint handle, string operation, byte[] input, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrEmpty(operation);
        if (input.Length == 0 || input.AsSpan().Contains((byte)0))
            throw new ArgumentException("Expected a UTF-8 JSON document.", nameof(input));
        var read = (delegate* unmanaged[Cdecl]<nint, byte*, byte*, nint, delegate* unmanaged[Cdecl]<nint, int>,
            nint, NativeChessDocument*, byte*, nuint, int>)NativeLibrary.GetExport(EnsureLoaded(), "lp_engine_chess_document");
        var release = (delegate* unmanaged[Cdecl]<NativeChessDocument*, void>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_chess_document_free");
        byte* error = stackalloc byte[512];
        NativeChessDocument result = default;
        var token = GCHandle.Alloc(ct);
        try
        {
            fixed (byte* name = NativeStringArgument(operation))
            fixed (byte* source = new byte[checked(input.Length + 1)])
            {
                input.CopyTo(new Span<byte>(source, input.Length));
                int rc = read(handle, name, source, 0, &IsCancelled, GCHandle.ToIntPtr(token), &result, error, 512);
                ct.ThrowIfCancellationRequested();
                if (rc != 0) throw new IOException(ReadFixedUtf8(error, 512));
                if (result.Json == null || result.Length > int.MaxValue || result.Status is < 200 or > 599)
                    throw new InvalidDataException("Invalid native chess response.");
                return new ChessDocument(result.Status,
                    JsonSerializer.Deserialize<JsonElement>(new ReadOnlySpan<byte>(result.Json, (int)result.Length)));
            }
        }
        finally { release(&result); token.Free(); }
    }
}
