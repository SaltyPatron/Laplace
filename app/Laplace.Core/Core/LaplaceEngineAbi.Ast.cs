using System.Runtime.InteropServices;

namespace Laplace.Engine.Core;

public static unsafe partial class LaplaceEngineAbi
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeAstNode
    {
        public byte* name;
        public uint symbol, start, end, parent;
        public byte error, missing, named, extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeAst
    {
        public NativeAstNode* nodes;
        public uint count, named, errors, missing, rootError;
    }

    public static bool HasGrammar(string grammar)
    {
        if (string.IsNullOrEmpty(grammar)) return false;
        var lookup = (delegate* unmanaged[Cdecl]<byte*, int>)
            NativeLibrary.GetExport(EnsureLoaded(), "lp_engine_has_grammar");
        fixed (byte* name = NativeStringArgument(grammar)) return lookup(name) != 0;
    }

    public static GrammarAst ParseAst(ReadOnlySpan<byte> utf8, string grammar)
    {
        ArgumentException.ThrowIfNullOrEmpty(grammar);
        var parse = (delegate* unmanaged[Cdecl]<byte*, byte*, nuint, NativeAst*, byte*, nuint, int>)
            NativeLibrary.GetExport(EnsureLoaded(), "lp_engine_parse_ast");
        var release = (delegate* unmanaged[Cdecl]<NativeAst*, void>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_ast_free");
        NativeAst result = default;
        byte* message = stackalloc byte[512];
        try
        {
            fixed (byte* name = NativeStringArgument(grammar))
            fixed (byte* data = utf8)
            {
                if (parse(name, data, (nuint)utf8.Length, &result, message, 512) != 0)
                    throw new InvalidDataException(ReadFixedUtf8(message, 512));
            }
            if (result.nodes == null || result.count == 0 || result.count > int.MaxValue)
                throw new InvalidDataException("Missing or oversized syntax tree.");

            var nodes = new List<LaplaceAstNode>((int)result.count);
            var names = new Dictionary<uint, string>();
            uint max = 0;
            for (int i = 0; i < result.count; i++)
            {
                ref readonly var item = ref result.nodes[i];
                if (item.symbol > ushort.MaxValue || item.start > item.end || item.end > utf8.Length ||
                    (i == 0 ? item.parent != GrammarAst.Root : item.parent >= i))
                    throw new InvalidDataException("Invalid syntax parent, type or byte range.");
                if (!names.ContainsKey(item.symbol))
                {
                    names.Add(item.symbol, Marshal.PtrToStringUTF8((nint)item.name) ??
                        throw new InvalidDataException("Syntax node has no type name."));
                    max = Math.Max(max, item.symbol);
                }
                nodes.Add(new LaplaceAstNode
                {
                    NodeTypeId = item.symbol, StartByte = item.start, EndByte = item.end, Parent = item.parent,
                    IsError = item.error, IsMissing = item.missing, IsNamed = item.named, IsExtra = item.extra
                });
            }
            var types = new string[max + 1];
            foreach (var pair in names) types[pair.Key] = pair.Value;
            return new GrammarAst(types, nodes, new GrammarAstDiagnostics(result.count, result.named,
                result.errors, result.missing, result.rootError));
        }
        finally { release(&result); }
    }
}
