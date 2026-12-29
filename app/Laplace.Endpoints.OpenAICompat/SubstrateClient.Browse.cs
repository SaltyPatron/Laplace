using System.Diagnostics;
using Laplace.Api.Contracts;
using Laplace.Engine.Core;

namespace Laplace.Endpoints.OpenAICompat;

internal sealed partial class SubstrateClient
{
    public Task<ExploreBrowseResponse> ExploreBrowseAsync(
        string query,
        string queryRootIdHex,
        IReadOnlyList<string> queryMemberIdsHex,
        int offset,
        int limit,
        int candidateCapacity,
        CancellationToken ct) =>
        ExploreBrowseAsync(
            query,
            queryRootIdHex,
            queryMemberIdsHex,
            Array.Empty<string>(),
            discover: true,
            offset,
            limit,
            candidateCapacity,
            ct);

    public async Task<ExploreBrowseResponse> ExploreBrowseAsync(
        string query,
        string queryRootIdHex,
        IReadOnlyList<string> queryMemberIdsHex,
        IReadOnlyList<string> variantRootIdsHex,
        bool discover,
        int offset,
        int limit,
        int candidateCapacity,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(candidateCapacity);

        var clock = Stopwatch.StartNew();
        var directId = LooksLikeEntityHex(query);
        var root = Hash128.ParseHex(directId ? query : queryRootIdHex);
        Hash128[] members = directId ? [] : queryMemberIdsHex.Select(Hash128.ParseHex).Distinct().ToArray();
        Hash128[] variants = directId ? [] : variantRootIdsHex.Select(Hash128.ParseHex)
            .Where(id => id != root).Distinct().ToArray();
        // Discovery pages the whole qualified union. Direct mode caps the named candidates.
        var request = new NameQuery(root, variants, members, discover, limit, offset,
            discover ? 0 : candidateCapacity);
        if (_engineRuntime?.Runtime is not INameReader reader)
            throw new SubstrateUnavailableException(_engineRuntime?.Unavailable ?? "Engine name reader unavailable.");
        try
        {
            var page = await Task.Run(() => reader.Names(request, ct), ct).ConfigureAwait(false);
            static decimal? ToDecimal(double? value) => value.HasValue ? checked((decimal)value.Value) : null;
            var hits = page.Hits.Select(static r => new ExploreBrowseHit(
                r.Id.ToHex(), r.Text, r.Tier,
                r.Tier switch { 0 => "unicode", 1 => "word", _ => "composition" },
                r.Matched.ToHex(), r.MatchKind, ToDecimal(r.Rating), ToDecimal(r.Deviation),
                ToDecimal(r.Confidence), r.Matches)).ToArray();
            clock.Stop();
            return new ExploreBrowseResponse(
                Object: "laplace.explore.browse",
                Query: query,
                Hits: hits,
                Receipt: new ExploreBrowseReceipt(
                    QueryRootIdHex: root.ToHex(),
                    QueryMemberIdsHex: members.Select(static id => id.ToHex()).ToArray(),
                    CandidateNames: page.Total,
                    CandidateCapacity: request.Capacity,
                    CandidateTruncated: page.Truncated,
                    MatchedEntities: page.Total,
                    Returned: hits.Length,
                    Offset: offset,
                    Limit: limit,
                    ElapsedUs: clock.Elapsed.Ticks / TimeSpan.TicksPerMicrosecond));
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or EntryPointNotFoundException)
        {
            throw new SubstrateUnavailableException("Browse query failed.", ex);
        }
    }

    public Task<ExploreLeaderboardResponse> ExploreLeaderboardAsync(
        int offset,
        int limit,
        string sort,
        short? tier,
        CancellationToken ct) =>
        ExploreLeaderboardAsync(offset, limit, sort, tier, null, ct);

    public async Task<ExploreLeaderboardResponse> ExploreLeaderboardAsync(
        int offset,
        int limit,
        string sort,
        short? tier,
        string? preferredLang,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (tier < 0) throw new ArgumentOutOfRangeException(nameof(tier));
        var normalized = sort.Trim().ToLowerInvariant() switch
        {
            "matches" or "witnesses" => "witnesses",
            "confidence" or "standing" or "rating" => "confidence",
            _ => throw new ArgumentException("Unknown leaderboard order.", nameof(sort))
        };
        var language = string.IsNullOrWhiteSpace(preferredLang) ? null : preferredLang.Trim();
        var clock = Stopwatch.StartNew();
        var page = await Task.Run(() => ReadSnapshot(view =>
            view.Leaderboard(offset, limit, normalized == "witnesses", tier, language), ct), ct).ConfigureAwait(false);
        var hits = page.Select(static r => new ExploreLeaderboardHit(
            r.IdHex, r.Label, r.Tier, r.Confidence, r.Rating, r.Deviation, r.Matches, r.PartsJson)).ToArray();
        return new ExploreLeaderboardResponse("laplace.explore.leaderboard", offset, limit, normalized,
            tier, clock.Elapsed.Ticks / TimeSpan.TicksPerMicrosecond, hits);
    }
}
