using Xunit;
using System.Runtime.InteropServices;
using Laplace.Engine.Core;

namespace Laplace.Engine.Core.Tests;

public class NativeInteropTests
{
    [Fact]
    public void ExplorerLayouts()
    {
        Assert.Equal(32, Marshal.SizeOf<LaplaceEngineAbi.NativeLabel>());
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
