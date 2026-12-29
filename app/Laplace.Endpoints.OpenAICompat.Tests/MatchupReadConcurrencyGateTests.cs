using System.Runtime.CompilerServices;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

/// <summary>
/// Matchup resolves its two independent operands concurrently, not as successive reads.
/// Chess players add the chess comparator (tape, source ratings, record, meetings), and
/// consensus standing is never displayed as source Elo.
/// </summary>
public sealed class MatchupReadConcurrencyGateTests
{
    [Theory]
    [InlineData("public Task<MatchupResponse?> MatchupAsync", "ResolvePair(view, [xRef, yRef])")]
    [InlineData("public async Task<MatchupVerdictResponse?> MatchupVerdictAsync", "ResolveTopicsAsync([xRef, yRef], ct)")]
    public void IndependentTopicResolution_UsesOneBatch(string signature, string batch)
    {
        var text = Read("app/Laplace.Endpoints.OpenAICompat/SubstrateClient.Matchup.cs");
        var method = ExtractMethod(text, signature);

        Assert.Equal(2, method.Split(batch, StringSplitOptions.None).Length);
        Assert.DoesNotContain("ResolveTopicAsync(xRef", method);
        Assert.DoesNotContain("ResolveTopicAsync(yRef", method);
    }

    [Fact]
    public void SnapshotResolution_SubmitsAllReferencesTogether()
    {
        var text = Read("app/Laplace.Endpoints.OpenAICompat/SubstrateClient.Matchup.cs");
        var method = ExtractMethod(text, "[] ResolvePair(Snapshot view");
        Assert.Equal(2, method.Split("view.Read(", StringSplitOptions.None).Length);
        Assert.Contains("EntitySection.ResolveRefs, prepared.Select(x => x.Id).ToArray()", method);
        Assert.Contains("terms: prepared.Select(x => x.Text).ToArray()", method);
    }

    private static string ExtractMethod(string text, string signaturePrefix)
    {
        var start = text.IndexOf(signaturePrefix, StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{signaturePrefix}' not found");
        var nextMethod = text.IndexOf("\n    /// <summary>", start + signaturePrefix.Length, StringComparison.Ordinal);
        var nextPrivate = text.IndexOf("\n    private ", start + signaturePrefix.Length, StringComparison.Ordinal);
        var nextInternal = text.IndexOf("\n    internal ", start + signaturePrefix.Length, StringComparison.Ordinal);
        var ends = new[] { nextMethod, nextPrivate, nextInternal }.Where(i => i > start).ToArray();
        var end = ends.Length == 0 ? text.Length : ends.Min();
        return text[start..end];
    }

    private static string Read(string repoRelative) => File.ReadAllText(RepoPath(repoRelative));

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
