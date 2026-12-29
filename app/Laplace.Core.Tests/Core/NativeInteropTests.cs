using Xunit;
using System.Runtime.InteropServices;
using Laplace.Engine.Core;

namespace Laplace.Engine.Core.Tests;

public class NativeInteropTests
{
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
