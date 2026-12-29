using Xunit;
using System.Runtime.InteropServices;
using Laplace.Engine.Core;

namespace Laplace.Engine.Core.Tests;

public class NativeInteropTests
{
    [Fact]
    public void SyntaxLayouts()
    {
        Assert.Equal(32, Marshal.SizeOf<LaplaceEngineAbi.NativeAstNode>());
        Assert.Equal(20, Marshal.OffsetOf<LaplaceEngineAbi.NativeAstNode>("parent").ToInt32());
        Assert.Equal(24, Marshal.OffsetOf<LaplaceEngineAbi.NativeAstNode>("error").ToInt32());
        Assert.Equal(32, Marshal.SizeOf<LaplaceEngineAbi.NativeAst>());
        Assert.Equal(24, Marshal.OffsetOf<LaplaceEngineAbi.NativeAst>("rootError").ToInt32());
        Assert.Equal(20, Marshal.SizeOf<LaplaceAstNode>());
    }

    [Theory]
    [InlineData("pgn", "[Event \"棋\"]\n\n1. e4 (1. d4) c5 *", "san", "d4", "variation")]
    [InlineData("json", "{\"é\":\"犬\"}", "string", "\"犬\"", "pair")]
    [InlineData("c", "int example(void) { return 3; }", "identifier", "example", "function_declarator")]
    public void SyntaxByteOffsets(string grammar, string source, string symbol, string token, string parent)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(source);
        using var ast = LaplaceEngineAbi.ParseAst(bytes, grammar);
        Assert.True(ast.Diagnostics.SyntaxComplete);
        Assert.Equal(GrammarAst.Root, ast.GetNode(0).Parent);
        var node = Assert.Single(Enumerable.Range(1, ast.NodeCount - 1).Select(ast.GetNode), n =>
            ast.NodeTypeName(n.NodeTypeId) == symbol &&
            System.Text.Encoding.UTF8.GetString(bytes, (int)n.StartByte, (int)(n.EndByte - n.StartByte)) == token);
        Assert.Equal(parent, ast.NodeTypeName(ast.GetNode((int)node.Parent).NodeTypeId));
    }

    [Fact]
    public void SyntaxErrorsArePreserved()
    {
        using var broken = LaplaceEngineAbi.ParseAst("{\"word\":"u8, "json");
        Assert.False(broken.Diagnostics.SyntaxComplete);
        Assert.True(broken.Diagnostics.ErrorNodeCount + broken.Diagnostics.MissingNodeCount > 0);
        Assert.False(LaplaceEngineAbi.HasGrammar("../json"));
        Assert.Throws<InvalidDataException>(() => LaplaceEngineAbi.ParseAst("{}"u8, "../json"));
    }

    [Fact]
    public void RankingLayouts()
    {
        Assert.Equal(32, Marshal.SizeOf<LaplaceEngineAbi.NativeDiagnostics>());
        Assert.Equal(16, Marshal.OffsetOf<LaplaceEngineAbi.NativeDiagnostics>("trace").ToInt32());
        Assert.Equal(40, Marshal.SizeOf<LaplaceEngineAbi.NativePositionQuery>());
        Assert.Equal(104, Marshal.SizeOf<LaplaceEngineAbi.NativeContinuation>());
        Assert.Equal(72, Marshal.OffsetOf<LaplaceEngineAbi.NativeContinuation>("games").ToInt32());
        Assert.Equal(96, Marshal.SizeOf<LaplaceEngineAbi.NativePosition>());
        Assert.Equal(64, Marshal.OffsetOf<LaplaceEngineAbi.NativePosition>("moves").ToInt32());
        Assert.Equal(28, Marshal.SizeOf<LaplaceEngineAbi.NativePeerQuery>());
        Assert.Equal(80, Marshal.SizeOf<LaplaceEngineAbi.NativePeer>());
        Assert.Equal(40, Marshal.OffsetOf<LaplaceEngineAbi.NativePeer>("paths").ToInt32());
        Assert.Equal(40, Marshal.SizeOf<LaplaceEngineAbi.NativeVertex>());
        Assert.Equal(88, Marshal.SizeOf<LaplaceEngineAbi.NativeEntityQuery>());
        Assert.Equal(192, Marshal.SizeOf<LaplaceEngineAbi.NativeEntity>());
        Assert.Equal(152, Marshal.OffsetOf<LaplaceEngineAbi.NativeEntity>("vertices").ToInt32());
        Assert.Equal(188, Marshal.OffsetOf<LaplaceEngineAbi.NativeEntity>("tier").ToInt32());
        Assert.Equal(24, Marshal.SizeOf<LaplaceEngineAbi.NativeEditionQuery>());
        Assert.Equal(128, Marshal.SizeOf<LaplaceEngineAbi.NativeEdition>());
        Assert.Equal(48, Marshal.OffsetOf<LaplaceEngineAbi.NativeEdition>("title").ToInt32());
        Assert.Equal(88, Marshal.OffsetOf<LaplaceEngineAbi.NativeEdition>("project").ToInt32());
        Assert.Equal(56, Marshal.SizeOf<LaplaceEngineAbi.NativeDivision>());
        Assert.Equal(32, Marshal.OffsetOf<LaplaceEngineAbi.NativeDivision>("entity").ToInt32());
        Assert.Equal(72, Marshal.SizeOf<LaplaceEngineAbi.NativeSalience>());
        Assert.Equal(64, Marshal.OffsetOf<LaplaceEngineAbi.NativeSalience>("ordinal").ToInt32());
        Assert.Equal(32, Marshal.SizeOf<LaplaceEngineAbi.NativeRankQuery>());
        Assert.Equal(24, Marshal.OffsetOf<LaplaceEngineAbi.NativeRankQuery>("count").ToInt32());
        Assert.Equal(32, Marshal.SizeOf<LaplaceEngineAbi.NativeRank>());
        Assert.Equal(8, Marshal.OffsetOf<LaplaceEngineAbi.NativeRank>("coverage").ToInt32());
    }

    [Fact]
    public void InventoryLayouts()
    {
        Assert.Equal(24, Marshal.SizeOf<LaplaceEngineAbi.NativeInventory>());
        Assert.Equal(16, Marshal.OffsetOf<LaplaceEngineAbi.NativeInventory>("entities").ToInt32());
        Assert.Equal(16, Marshal.SizeOf<LaplaceEngineAbi.NativeHealth>());
        Assert.Equal(8, Marshal.OffsetOf<LaplaceEngineAbi.NativeHealth>("ready").ToInt32());
        Assert.Equal(20, Marshal.SizeOf<LaplaceEngineAbi.NativeSource>());
        Assert.Equal(16, Marshal.OffsetOf<LaplaceEngineAbi.NativeSource>("limit").ToInt32());
        Assert.Equal(16, Marshal.SizeOf<LaplaceEngineAbi.NativeAttribution>());
        Assert.Equal(48, Marshal.SizeOf<LpEngineWitnessShare>());
        Assert.Equal(40, Marshal.OffsetOf<LpEngineWitnessShare>("share_bp").ToInt32());
    }

    [Fact]
    public void ExplorerLayouts()
    {
        Assert.Equal(32, Marshal.SizeOf<LaplaceEngineAbi.NativeLabel>());
        Assert.Equal(24, Marshal.SizeOf<LaplaceEngineAbi.NativeSenseQuery>());
        Assert.Equal(24, Marshal.SizeOf<LaplaceEngineAbi.NativeBands>());
        Assert.Equal(64, Marshal.SizeOf<LaplaceEngineAbi.NativeBandRow>());
        Assert.Equal(56, Marshal.OffsetOf<LaplaceEngineAbi.NativeBandRow>("band").ToInt32());
        Assert.Equal(168, Marshal.SizeOf<LaplaceEngineAbi.NativeSense>());
        Assert.Equal(144, Marshal.OffsetOf<LaplaceEngineAbi.NativeSense>("confidence").ToInt32());
        Assert.Equal(240, Marshal.SizeOf<LaplaceEngineAbi.NativeEdge>());
        Assert.Equal(128, Marshal.OffsetOf<LaplaceEngineAbi.NativeEdge>("mask").ToInt32());
        Assert.Equal(224, Marshal.OffsetOf<LaplaceEngineAbi.NativeEdge>("hops").ToInt32());
        Assert.Equal(232, Marshal.OffsetOf<LaplaceEngineAbi.NativeEdge>("tier").ToInt32());
        Assert.Equal(136, Marshal.SizeOf<LaplaceEngineAbi.NativePlayer>());
        Assert.Equal(112, Marshal.OffsetOf<LaplaceEngineAbi.NativePlayer>("games").ToInt32());
        Assert.Equal(48, Marshal.SizeOf<LaplaceEngineAbi.NativeLeaders>());
        Assert.Equal(56, Marshal.SizeOf<LaplaceEngineAbi.NativeWalk>());
        Assert.Equal(72, Marshal.SizeOf<LaplaceEngineAbi.NativeWeb>());
        Assert.Equal(72, Marshal.SizeOf<LaplaceEngineAbi.NativeRoster>());
    }

    [Fact]
    public void CodePageLayouts()
    {
        static void Check<T>(int size, string[] fields, int[] offsets)
        {
            Assert.Equal(size, Marshal.SizeOf<T>());
            for (int i = 0; i < fields.Length; i++)
                Assert.Equal(offsets[i], Marshal.OffsetOf<T>(fields[i]).ToInt32());
        }
        Check<LpEngineCodeFile>(56, ["file","path","source","sourceBytes","declarations","ordinal","count"],
            [0,16,24,32,40,48,52]);
        Check<LpEngineDeclaration>(96, ["kind","name","source","kindText","nameText","sourceText",
            "kindBytes","nameBytes","sourceBytes"], [0,16,32,48,56,64,72,80,88]);
        Check<LpEngineCodeHit>(96, ["file","unit","excerpt","matchedKeys","totalHits","path","snippet",
            "snippetBytes","tier"], [0,16,32,48,56,64,72,80,88]);
    }

    [Fact]
    public void ExtendedChessLayout()
    {
        Assert.Equal(48, Marshal.SizeOf<LpEngineChessRequest>());
        Assert.Equal(416, Marshal.SizeOf<LpEngineChessResponse>());
        Assert.Equal(88, Marshal.SizeOf<LpEngineChessRequestV2>());
        Assert.Equal(680, Marshal.SizeOf<LpEngineChessResponseV2>());
        string[] fields = ["request", "temperature", "seed", "uci_moves", "nuci_moves", "cancel_flag"];
        int[] offsets = [0,48,56,64,72,80];
        for (int i = 0; i < fields.Length; i++)
            Assert.Equal(offsets[i], Marshal.OffsetOf<LpEngineChessRequestV2>(fields[i]).ToInt32());
        Assert.Equal(416, Marshal.OffsetOf<LpEngineChessResponseV2>("npv").ToInt32());
        Assert.Equal(420, Marshal.OffsetOf<LpEngineChessResponseV2>("pv").ToInt32());
    }

    [Fact]
    public void PoolStatusLayout()
    {
        Assert.Equal(112, Marshal.SizeOf<LpEnginePoolStatus>());
        string[] fields = ["Capacity","Active","Waiting","Peak","Interactive","Turn","Background","Chess",
            "Leases","CacheHits","CacheMisses","PathHits","PathMisses","SalienceHits","RegistryHits",
            "CacheBytes","CacheEntries","Evictions"];
        for (int i = 0; i < fields.Length; i++)
            Assert.Equal(i < 8 ? i * 4 : 32 + (i - 8) * 8,
                Marshal.OffsetOf<LpEnginePoolStatus>(fields[i]).ToInt32());
    }

    [Fact]
    public void SubjectPageLayout()
    {
        Assert.Equal(104, Marshal.SizeOf<LpEngineSubject>());
        string[] names = ["subject", "claim", "relation", "target", "confidence", "matches", "text", "length", "tier"];
        int[] offsets = [0, 16, 32, 48, 64, 72, 80, 88, 96];
        for (int i=0; i<names.Length; ++i)
            Assert.Equal(offsets[i], Marshal.OffsetOf<LpEngineSubject>(names[i]).ToInt32());
    }

    [Fact]
    public void NativeIdentity_ResolvesCodepointAndTextDeterministically()
    {
        var cpA = Hash128.Codepoint('A');
        Assert.Equal("32684bfa28c0c84d6f210511aace0efc", cpA.ToHex());
        Assert.Equal(cpA, Hash128.Text("A"));
    }
}
