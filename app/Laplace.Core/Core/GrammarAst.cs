using System.Runtime.InteropServices;
using System.Text;

namespace Laplace.Engine.Core;

[StructLayout(LayoutKind.Sequential)]
public readonly struct GrammarAstDiagnostics
{
    public readonly ulong AstNodeCount;
    public readonly ulong SyntaxNodeCount;
    public readonly ulong ErrorNodeCount;
    public readonly ulong MissingNodeCount;
    public readonly uint RootHasError;
    private readonly uint _reserved;

    public GrammarAstDiagnostics(ulong astNodeCount, ulong syntaxNodeCount, ulong errorNodeCount, ulong missingNodeCount, uint rootHasError)
    {
        AstNodeCount = astNodeCount;
        SyntaxNodeCount = syntaxNodeCount;
        ErrorNodeCount = errorNodeCount;
        MissingNodeCount = missingNodeCount;
        RootHasError = rootHasError;
        _reserved = 0;
    }

    public bool SyntaxComplete => RootHasError == 0 && ErrorNodeCount == 0 && MissingNodeCount == 0;
}

public sealed unsafe class GrammarAst : IDisposable
{
    public const uint Root = uint.MaxValue;

    private readonly string[] _names;
    private readonly List<LaplaceAstNode> _nodes;
    private readonly GrammarAstDiagnostics _diag;

    internal GrammarAst(string[] names, List<LaplaceAstNode> nodes, GrammarAstDiagnostics diag)
    {
        _names = names;
        _nodes = nodes;
        _diag = diag;
    }

    public nint Handle => 0;
    public int NodeCount => _nodes.Count;
    public GrammarAstDiagnostics Diagnostics => _diag;

    public LaplaceAstNode GetNode(int index)
    {
        if ((uint)index >= (uint)_nodes.Count) throw new ArgumentOutOfRangeException(nameof(index));
        return _nodes[index];
    }

    public string? NodeTypeName(uint nodeTypeId) =>
        nodeTypeId < (uint)_names.Length ? _names[nodeTypeId] : null;

    public bool NodeTypeIs(uint nodeTypeId, ReadOnlySpan<byte> utf8Name) =>
        NodeTypeName(nodeTypeId) is { } name && Encoding.UTF8.GetByteCount(name) == utf8Name.Length
        && utf8Name.SequenceEqual(Encoding.UTF8.GetBytes(name));

    public void Dispose() { }
}
