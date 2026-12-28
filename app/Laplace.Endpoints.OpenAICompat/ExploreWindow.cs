using Laplace.Api.Contracts;

namespace Laplace.Endpoints.OpenAICompat;

// Readers order the entire eligible set before limiting it. A bounded read
// includes one extra row to distinguish a full last page from a partial list.
internal readonly record struct ExploreWindow(int Limit, int Offset = 0)
{
    public static bool Valid(int? limit) => limit is null or >= -1 and < int.MaxValue;

    public bool CanPage => Limit > 0 && Offset >= 0 && (long)Offset + Limit < int.MaxValue;

    public int Probe => Limit == -1 && Offset == 0 ? -1
        : CanPage || (Limit == 0 && Offset == 0) ? checked(Offset + Limit + 1)
        : throw new ArgumentOutOfRangeException(nameof(Limit));

    public (IReadOnlyList<T> Rows, bool More) Slice<T>(IReadOnlyList<T> rows)
    {
        if (Probe < 0 || (Offset == 0 && rows.Count <= Limit)) return (rows, false);
        return (rows.Skip(Offset).Take(Limit).ToArray(), rows.Count > Offset + Limit);
    }

    public ExploreAdjacencyResponse Page(ExploreAdjacencyResponse read)
    {
        var before = new List<ExploreAdjacencyRow>();
        var after = new List<ExploreAdjacencyRow>();
        foreach (var row in read.Items)
        {
            (row.Direction switch
            {
                "precedes" => before,
                "follows" => after,
                _ => throw new InvalidOperationException("Unknown adjacency direction.")
            }).Add(row);
        }
        var (left, moreLeft) = Slice(before);
        var (right, moreRight) = Slice(after);
        return read with { Items = [.. left, .. right], Offset = Offset,
            PrecedesMore = moreLeft, FollowsMore = moreRight };
    }

    public ExploreCooccurrenceResponse Page(ExploreCooccurrenceResponse read)
    {
        var (items, more) = Slice(read.Items);
        return read with { Items = items, Offset = Offset, HasMore = more };
    }
}
