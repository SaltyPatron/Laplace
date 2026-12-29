using Laplace.Api.Contracts;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public class ExploreWindowTests
{
    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(0, 1, true)]
    [InlineData(40, 40, false)]
    [InlineData(40, 41, true)]
    [InlineData(80, 79, false)]
    [InlineData(80, 80, false)]
    [InlineData(80, 81, true)]
    [InlineData(100, 0, false)]
    [InlineData(100, 100, false)]
    [InlineData(100, 101, true)]
    [InlineData(-1, 1200, false)]
    public void OnlyAnExtraRowConfirmsMore(int limit, int available, bool expected)
    {
        var page = new ExploreWindow(limit);
        Assert.Equal(limit == -1 ? -1 : limit + 1, page.Probe);
        var (rows, more) = page.Slice(Enumerable.Range(1, available).ToArray());
        Assert.Equal(expected, more);
        Assert.Equal(Enumerable.Range(1, expected ? limit : available), rows);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(100, 101)]
    [InlineData(201, 0)]
    [InlineData(1, 200)]
    public void PagesPreserveBothDirectionsEvenWithEqualCounts(int before, int after)
    {
        static IEnumerable<ExploreAdjacencyRow> Make(string direction, int count) =>
            Enumerable.Range(1, count).Select(i => new ExploreAdjacencyRow(direction, i.ToString(), "label", 2, 1));
        var seen = new List<ExploreAdjacencyRow>();
        for (int offset = 0; ; offset += 100)
        {
            var page = new ExploreWindow(100, offset);
            var result = page.Page(new ExploreAdjacencyResponse("subject",
                [.. Make("precedes", before).Take(page.Probe), .. Make("follows", after).Take(page.Probe)]));
            Assert.Equal(offset, result.Offset);
            Assert.Equal(before > offset + 100, result.PrecedesMore);
            Assert.Equal(after > offset + 100, result.FollowsMore);
            seen.AddRange(result.Items);
            if (!result.PrecedesMore && !result.FollowsMore) break;
        }
        Assert.Equal(Make("precedes", before), seen.Where(r => r.Direction == "precedes"));
        Assert.Equal(Make("follows", after), seen.Where(r => r.Direction == "follows"));
    }

    [Fact]
    public void CooccurrenceDoesNotCountPathsAsPeers()
    {
        var read = new ExploreCooccurrenceResponse("subject",
            [new("a", "first", 100, 0.2), new("b", "second", 100, 0.2)],
            PathsExamined: 100, PathsTotal: 500, RadiusClipped: 2, Truncated: true);
        Assert.True(new ExploreWindow(1).Page(read).HasMore);
        var last = new ExploreWindow(1, 1).Page(read);
        Assert.False(last.HasMore);
        Assert.Equal("b", Assert.Single(last.Items).PeerIdHex);
        Assert.True(last.Truncated);
        Assert.Equal(100, last.PathsExamined);
        Assert.Equal(500, last.PathsTotal);
        Assert.Equal(2, last.RadiusClipped);
    }

    [Fact]
    public void InvalidRequestsCannotWrapOrSelectAll()
    {
        Assert.False(ExploreWindow.Valid(-2));
        Assert.False(ExploreWindow.Valid(int.MaxValue));
        Assert.False(new ExploreWindow(1, -1).CanPage);
        Assert.False(new ExploreWindow(1, int.MaxValue - 1).CanPage);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ExploreWindow(-2).Probe);
    }
}
