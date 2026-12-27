using Laplace.Api.Contracts;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class QueryCapacityContractTests
{
    [Theory]
    [InlineData("reason", "b")]
    [InlineData("is_a", "b")]
    [InlineData("what_is", null)]
    [InlineData("walk", null)]
    public void RecallFrontiersUseTheSameControls(string shape, string? second)
    {
        var req = new QueryRequest(Topic: "a", Topic2: second);
        var defaults = QueryDials.From(req);
        Assert.Equal(Laplace.Data.RecallShape.Depth, defaults.Depth);
        Assert.Equal(Laplace.Data.RecallShape.Breadth, defaults.Breadth);
        Assert.Null(QueryDials.InvalidInput(req with { Depth = 97, Breadth = 113, Limit = 1203 }, shape));
        Assert.NotNull(QueryDials.InvalidInput(req with { Breadth = -1 }, shape));
    }

    [Fact]
    public void RecallRejectsUnsupportedControls()
    {
        var req = new QueryRequest(Topic: "a", Topic2: "b", RelationType: "predicate");
        Assert.Null(QueryDials.InvalidInput(req, "reason"));
        Assert.NotNull(QueryDials.InvalidInput(req, "is_a"));
        Assert.NotNull(QueryDials.InvalidInput(new QueryRequest(Topic: "a", Depth: 1), "define"));
    }

    [Fact]
    public void QueryDials_PreserveCallerCapacityAboveLegacyCeilings()
    {
        var request = new QueryRequest(
            Topic: "whale",
            Depth: 97,
            Breadth: 113,
            Steps: 701,
            MaxStride: 89,
            Limit: 1203);

        var dials = QueryDials.From(request);

        Assert.Equal(97, dials.Depth);
        Assert.Equal(113, dials.Breadth);
        Assert.Equal(701, dials.Steps);
        Assert.Equal(89, dials.MaxStride);
        Assert.Equal(1203, dials.Limit);
    }

    [Fact]
    public void QueryDials_PreserveZeroInsteadOfPromotingWork()
    {
        var dials = QueryDials.From(new QueryRequest(
            Topic: "whale", Depth: 0, Breadth: 0, Steps: 0, MaxStride: 0, Limit: 0));

        Assert.Equal(0, dials.Depth);
        Assert.Equal(0, dials.Breadth);
        Assert.Equal(0, dials.Steps);
        Assert.Equal(0, dials.MaxStride);
        Assert.Equal(0, dials.Limit);
    }
}
