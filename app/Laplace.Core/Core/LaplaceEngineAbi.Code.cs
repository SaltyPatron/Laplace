using System.Runtime.InteropServices;
using System.Text;
using Laplace.Native;

namespace Laplace.Engine.Core;

public sealed record CodeDeclaration(Hash128 KindId, Hash128 NameId, Hash128 SourceId,
    string Kind, string Name, string Source);
public sealed record CodeFile(int Ordinal, Hash128 File, string Path, string? Source,
    CodeDeclaration[] Declarations);
public sealed record CodeHit(Hash128 File, Hash128 Unit, Hash128 Excerpt, long MatchedKeys, long TotalHits,
    string Path, string Snippet, short Tier)
{
    public int MatchedKeyCount => System.Numerics.BitOperations.PopCount(unchecked((ulong)MatchedKeys));
}

public interface ICodeReader
{
    const int PreviewBytes = 2048;
    CodeFile[] CodeSymbols(Hash128[] files, bool includeText, Hash128 declaration,
        string? snapshot, CancellationToken ct);
    CodeHit[] CodeSearch(Hash128[] terms, string? filter, int limit, int offset, int previewBytes,
        string? snapshot, CancellationToken ct);
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct LpEngineDeclaration
{
    public lp_id kind, name, source;
    public byte* kindText, nameText, sourceText;
    public nuint kindBytes, nameBytes, sourceBytes;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct LpEngineCodeFile
{
    public lp_id file;
    public byte* path, source;
    public nuint sourceBytes;
    public LpEngineDeclaration* declarations;
    public int ordinal, count;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct LpEngineCodeHit
{
    public lp_id file, unit, excerpt;
    public long matchedKeys, totalHits;
    public byte* path, snippet;
    public nuint snippetBytes;
    public short tier;
}

public static unsafe partial class LaplaceEngineAbi
{
    private static byte[]? NativeStringArgument(string? value)
    {
        if (value?.Contains('\0') == true) throw new ArgumentException("Embedded NUL in native string argument.");
        return value == null ? null : Encoding.UTF8.GetBytes(value + "\0");
    }

    private static string CodeText(byte* p, nuint length) =>
        p == null ? throw new InvalidDataException("Missing selected source component.") :
        Encoding.UTF8.GetString(p, checked((int)length));

    internal static CodeFile[] CodeSymbols(nint handle, Hash128[] files, bool includeText,
        Hash128 declaration, string? snapshot, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(files);
        ct.ThrowIfCancellationRequested();
        EnsureLoaded();
        var read = (delegate* unmanaged[Cdecl]<nint, lp_id*, int, int, lp_id*, byte*, LpEngineAuthorityScope*,
            delegate* unmanaged[Cdecl]<nint, int>, nint, LpEngineCodeFile**, int*, byte*, nuint, int>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_code_symbols");
        var release = (delegate* unmanaged[Cdecl]<LpEngineCodeFile*, int, void>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_code_symbols_free");
        LpEngineCodeFile* page = null;
        int count = 0;
        byte* error = stackalloc byte[512];
        var predicate = declaration.ToNative();
        var token = GCHandle.Alloc(ct);
        try
        {
            fixed (lp_id* ids = Array.ConvertAll(files, id => id.ToNative()))
            fixed (byte* snap = NativeStringArgument(snapshot))
            {
                int rc = read(handle, ids, files.Length, includeText ? 1 : 0, &predicate, snap, null,
                    &IsCancelled, GCHandle.ToIntPtr(token), &page, &count, error, 512);
                ct.ThrowIfCancellationRequested();
                if (rc != 0) throw new IOException(ReadFixedUtf8(error, 512));
            }
            if (count < 0 || count > files.Length || (page == null && count != 0))
                throw new InvalidDataException("Invalid file page.");
            var result = new CodeFile[count];
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                ref var f = ref page[i];
                if (f.ordinal <= 0 || f.ordinal > files.Length || f.count < 0 ||
                    (f.count != 0 && f.declarations == null) || (f.source != null) != includeText)
                    throw new InvalidDataException("Invalid file span.");
                var declarations = new CodeDeclaration[f.count];
                for (int j = 0; j < f.count; j++)
                {
                    ref var d = ref f.declarations[j];
                    declarations[j] = new(Hash128.FromNative(d.kind), Hash128.FromNative(d.name),
                        Hash128.FromNative(d.source), CodeText(d.kindText, d.kindBytes),
                        CodeText(d.nameText, d.nameBytes), CodeText(d.sourceText, d.sourceBytes));
                }
                result[i] = new(f.ordinal, Hash128.FromNative(f.file),
                    Marshal.PtrToStringUTF8((nint)f.path) ?? throw new InvalidDataException("Missing file path."),
                    includeText ? CodeText(f.source, f.sourceBytes) : null, declarations);
            }
            return result;
        }
        finally
        {
            token.Free();
            release(page, count);
        }
    }

    internal static CodeHit[] CodeSearch(nint handle, Hash128[] terms, string? filter, int limit, int offset,
        int previewBytes, string? snapshot, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ct.ThrowIfCancellationRequested();
        EnsureLoaded();
        var read = (delegate* unmanaged[Cdecl]<nint, lp_id*, int, byte*, int, int, int, byte*,
            LpEngineAuthorityScope*, delegate* unmanaged[Cdecl]<nint, int>, nint,
            LpEngineCodeHit**, int*, byte*, nuint, int>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_code_search");
        var release = (delegate* unmanaged[Cdecl]<LpEngineCodeHit*, int, void>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_code_search_free");
        LpEngineCodeHit* page = null;
        int count = 0;
        byte* error = stackalloc byte[512];
        var token = GCHandle.Alloc(ct);
        try
        {
            fixed (lp_id* ids = Array.ConvertAll(terms, id => id.ToNative()))
            fixed (byte* path = NativeStringArgument(filter))
            fixed (byte* snap = NativeStringArgument(snapshot))
            {
                int rc = read(handle, ids, terms.Length, path, limit, offset, previewBytes, snap, null,
                    &IsCancelled, GCHandle.ToIntPtr(token), &page, &count, error, 512);
                ct.ThrowIfCancellationRequested();
                if (rc != 0) throw new IOException(ReadFixedUtf8(error, 512));
            }
            if (count < 0 || count > limit || (page == null && count != 0))
                throw new InvalidDataException("Invalid code search page.");
            var result = new CodeHit[count];
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                ref var h = ref page[i];
                result[i] = new(Hash128.FromNative(h.file), Hash128.FromNative(h.unit), Hash128.FromNative(h.excerpt),
                    h.matchedKeys, h.totalHits, Marshal.PtrToStringUTF8((nint)h.path) ??
                    throw new InvalidDataException("Missing code path."), CodeText(h.snippet, h.snippetBytes), h.tier);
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
