using System.Collections;

namespace Laplace.Chess.Service;

/// <summary>
/// Compact immutable read indexes for one projected FIDE publication generation.
///
/// The FIDE estate contains ~1.5M+ players. Rather than pinning a ~1.5 GB materialized
/// canonical-name/token table or three redundant <see cref="FideRatingList.Player"/>[] copies
/// in Gen2 heap on small hosting VMs, this index retains one deduplicated player array, an
/// id-to-ordinal map, and three 4-byte-per-entry ranked ordinal planes. Name searches stream
/// over the player array with zero retained heap overhead.
/// </summary>
internal sealed class FideRatingIndex
{
    internal readonly record struct NameEntry(
        FideRatingList.Player Player,
        string CanonicalName,
        string CompactCanonicalName,
        string[] Tokens);

    private readonly FideRatingList.Player[] _players;
    private readonly Dictionary<string, int> _byId;
    private readonly int[] _standard;
    private readonly int[] _rapid;
    private readonly int[] _blitz;

    internal FideRatingIndex(FideRatingList.Player[] players)
    {
        var byId = new Dictionary<string, int>(players.Length, StringComparer.Ordinal);
        var unique = new List<FideRatingList.Player>(players.Length);
        foreach (var player in players)
        {
            if (byId.TryGetValue(player.FideId, out int existingIndex))
            {
                if (unique[existingIndex] != player)
                    throw new InvalidDataException(
                        $"FIDE publication contains conflicting projected records for {player.FideId}.");
                continue;
            }
            byId.Add(player.FideId, unique.Count);
            unique.Add(player);
        }

        // Repeated provider records may project to the same player. Index the
        // identity once in every view; never select an arbitrary conflicting
        // rating or manufacture a combined record. The source artifact remains
        // unchanged, including fields outside this display projection.
        _players = unique.ToArray();
        _byId = byId;
        _standard = RankedIndices(_players, static p => p.Standard);
        _rapid = RankedIndices(_players, static p => p.Rapid);
        _blitz = RankedIndices(_players, static p => p.Blitz);
    }

    internal FideRatingList.Player[] Players => _players;

    /// <summary>Lazy canonical-name projection (zero retained heap overhead).</summary>
    internal IEnumerable<NameEntry> Names => _players.Select(CreateNameEntry);

    internal static NameEntry CreateNameEntry(FideRatingList.Player p)
    {
        string canonical = PlayerAlias.Canonical(p.Name);
        return new NameEntry(
            p,
            canonical,
            canonical.Replace(" ", "", StringComparison.Ordinal),
            canonical.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    internal bool TryFindById(string fideId, out FideRatingList.Player player)
    {
        if (_byId.TryGetValue(fideId, out int idx))
        {
            player = _players[idx];
            return true;
        }
        player = null!;
        return false;
    }

    internal IReadOnlyList<FideRatingList.Player> Ranked(string mode)
        => new IndexedPlayerList(_players, mode switch
        {
            "rapid" => _rapid,
            "blitz" => _blitz,
            _ => _standard,
        });

    private static int[] RankedIndices(
        FideRatingList.Player[] players,
        Func<FideRatingList.Player, int> rating)
    {
        int count = 0;
        for (int i = 0; i < players.Length; i++)
            if (rating(players[i]) > 0) count++;

        var indices = new int[count];
        int pos = 0;
        for (int i = 0; i < players.Length; i++)
            if (rating(players[i]) > 0) indices[pos++] = i;

        Array.Sort(indices, (a, b) =>
        {
            var pa = players[a];
            var pb = players[b];
            int cmp = rating(pb).CompareTo(rating(pa));
            if (cmp != 0) return cmp;
            cmp = StringComparer.OrdinalIgnoreCase.Compare(pa.Name, pb.Name);
            if (cmp != 0) return cmp;
            return StringComparer.Ordinal.Compare(pa.FideId, pb.FideId);
        });
        return indices;
    }

    private sealed class IndexedPlayerList(FideRatingList.Player[] players, int[] indices)
        : IReadOnlyList<FideRatingList.Player>
    {
        public int Count => indices.Length;
        public FideRatingList.Player this[int index] => players[indices[index]];
        public IEnumerator<FideRatingList.Player> GetEnumerator()
        {
            for (int i = 0; i < indices.Length; i++)
                yield return players[indices[i]];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
