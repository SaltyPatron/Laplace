using System.Runtime.CompilerServices;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

/// <summary>
/// Both transports use the same bounded native page including band names.
/// </summary>
public sealed class LeaderBandCatalogGateTests
{
    [Fact]
    public void Leaders_UsesOneNamedSetWiseReadWithoutLiveCountAggregate()
    {
        var text = Read("app/Laplace.Endpoints.OpenAICompat/SubstrateClient.Matchup.cs");
        var method = ExtractMethod(text, "public Task<IReadOnlyList<BandLeaders>> LeadersAsync(int[] bands, int perBand, string?");

        Assert.Contains("reader.BandLeaders(bands, perBand, preferredLang, null, ct)", method);
        Assert.DoesNotContain("NpgsqlSubstrateReads.", method);
        Assert.DoesNotContain("RelationBandsAsync(", method);
        Assert.DoesNotContain("Task.WhenAll", method);
    }

    [Fact]
    public void NamedLeaderRead_UsesNativeCatalogAndNeverLiveCensus()
    {
        var mcp = Read("app/Laplace.Mcp/SubstrateTools.cs");
        var abi = Read("app/Laplace.Core/Core/LaplaceEngineAbi.Explore.cs");
        var catalog = Read("app/Laplace.Core/Core/SqlCatalog.cs");
        Assert.Contains(".BandLeaders(bands, per, null, null, ct)", mcp);
        Assert.Contains("ReadProjection<NativeBandRow, NamedLeader>", abi);
        Assert.Contains("\"lp_engine_band_leaders\"", abi);
        Assert.DoesNotContain("ClaimLeadersNamedAsync", mcp);
        Assert.DoesNotContain("leaders.native_named", catalog);
        Assert.DoesNotContain("LATERAL public.laplace_leaderboard", catalog);
        Assert.DoesNotContain("public.laplace_leaderboard(", catalog);
        Assert.DoesNotContain("const string WalkBranches =", catalog);
        Assert.Contains("view.Leaderboard(", Read("app/Laplace.Endpoints.OpenAICompat/SubstrateClient.Browse.cs"));
        Assert.Contains("view.WalkBranches(", Read("app/Laplace.Mcp/SubstrateTools.Graph.cs"));
    }

    private static string ExtractMethod(string text, string signaturePrefix)
    {
        var start = text.IndexOf(signaturePrefix, StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{signaturePrefix}' not found");
        var nextMethod = text.IndexOf("\n    /// <summary>", start + signaturePrefix.Length, StringComparison.Ordinal);
        return nextMethod > start ? text[start..nextMethod] : text[start..];
    }

    private static string Read(string repoRelative)
    {
        var path = RepoPath(repoRelative);
        var text = File.ReadAllText(path);
        var dir = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
        if (Path.GetExtension(path) == ".def" && Directory.Exists(dir))
            text += "\n" + string.Join("\n", Directory.GetFiles(dir, "*.def").OrderBy(f => f).Select(File.ReadAllText));
        return text;
    }

    private static string RepoPath(string repoRelative) =>
        Path.Combine(RepoRoot(), repoRelative.Replace('/', Path.DirectorySeparatorChar));

    private static string RepoRoot([CallerFilePath] string thisFile = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(thisFile)!);
        while (dir is not null &&
               !(Directory.Exists(Path.Combine(dir.FullName, "db"))
                 && Directory.Exists(Path.Combine(dir.FullName, "app"))))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new InvalidOperationException("repo root not found above test source");
    }
}
