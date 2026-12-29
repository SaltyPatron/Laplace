using System.Runtime.InteropServices;
using System.Text;
using Laplace.Native;

namespace Laplace.Engine.Core;

public sealed record EvidenceLabel(Hash128 Id, string Text);
public sealed record LexicalSense(Hash128 Sense, EvidenceLabel Lemma, EvidenceLabel Language, EvidenceLabel Synset,
    EvidenceLabel? Gloss, double Confidence, long Witnesses, long Arity)
{
    public string SenseIdHex => Sense.ToHex();
    public string SynsetIdHex => Synset.Id.ToHex();
    public string SynsetLabel => Gloss is { Text.Length: > 0 } ? Gloss.Text : Synset.Text;
    public decimal EffMu => (decimal)Confidence;
}
public interface ILexicalReader
{
    LexicalSense[] LexicalSenses(Hash128 term, int limit, bool edition, string? snapshot, CancellationToken ct);
}
public sealed record EvidenceEdge(EvidenceLabel? Source, EvidenceLabel? Relation, EvidenceLabel? Target,
    EvidenceLabel Claim, TrajectoryMask? Mask, double Rating, double Deviation, double Volatility,
    double Confidence, double Cost, double CompleteWeight, long Matches, long Witnesses, int Hops, int Parent,
    short Tier, bool Forward, bool Refuted, bool Truncated);
public sealed record RosterPlayer(EvidenceLabel Name, Hash128? Fide, EvidenceLabel? Digits, EvidenceLabel? Title,
    long Games, long Total, bool Registered, bool Truncated);
public sealed record PlayerQuery(Hash128[]? Keys, Hash128? Fide, int Limit, int Offset, int Capacity,
    short[]? Tiers = null, int[]? Bits = null, TrajectoryMask? Required = null, (long Lo, long Hi)? Hilbert = null);
public sealed record LeaderQuery(Hash128[]? Predicates, TrajectoryMask? Required, short? Tier, long Minimum,
    int Limit, int Offset, bool ByMatches);
public sealed record WalkQuery(Hash128 Seed, Hash128[]? Relations, double HopTax,
    int Depth, int Breadth, int Limit, bool Directed);
public sealed record WebQuery(Hash128 Seed, Hash128 Member, Hash128 Trajectory, double HopTax,
    int Hops, int Fanout, int MaxNodes);
public readonly record struct EngineHealth(long Registrations, bool RegistryReady, bool MaskPresent, LpEnginePoolStatus Pool);
public sealed record SubstrateInventory(string Fingerprint, bool HasEntities, bool HasStandings, string EstateJson);
public interface IEngineInventory
{
    EngineHealth Health(CancellationToken ct);
    SubstrateInventory Inventory(CancellationToken ct);
    EvidenceEdge[] SourceRoster(Hash128 source, int limit, string? snapshot, CancellationToken ct);
    EngineWitnessShare[] WitnessAttributionBp(Hash128[] claims, string? snapshot, CancellationToken ct);
}
public sealed record NamedLeader(int Band, string BandName, string ClaimId, string Parts, double Confidence,
    long Witnesses, string Trajectory);
public interface IExplorerReader
{
    NamedLeader[] BandLeaders(int[] bands, int perBand, string? language, string? snapshot, CancellationToken ct);
    EvidenceEdge[] Leaderboard(LeaderQuery query, string? snapshot, CancellationToken ct);
    EvidenceEdge[] GraphWalk(WalkQuery query, string? snapshot, CancellationToken ct);
    EvidenceEdge[] EntityWeb(WebQuery query, string? snapshot, CancellationToken ct);
    RosterPlayer[] ChessPlayers(PlayerQuery query, string? snapshot, CancellationToken ct);
}

public static unsafe partial class LaplaceEngineAbi
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeLabel
    {
        public lp_id id;
        public byte* text;
        public nuint length;
        public readonly EvidenceLabel? Read() => text == null ? null :
            new(Hash128.FromNative(id), Encoding.UTF8.GetString(text, checked((int)length)));
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeSenseQuery
    {
        public lp_id term;
        public int limit, edition;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeSense
    {
        public lp_id sense;
        public NativeLabel lemma, language, synset, gloss;
        public double confidence;
        public long witnesses, arity;

        public readonly LexicalSense Read() => new(Hash128.FromNative(sense),
            lemma.Read() ?? throw new InvalidDataException("Missing sense lemma."),
            language.Read() ?? throw new InvalidDataException("Missing sense language."),
            synset.Read() ?? throw new InvalidDataException("Missing sense synset."),
            gloss.Read(), confidence, witnesses, arity);
    }

    internal static LexicalSense[] LexicalSenses(nint handle, Hash128 term, int limit, bool edition,
        string? snapshot, CancellationToken ct)
    {
        NativeSenseQuery query = new() { term = term.ToNative(), limit = limit, edition = edition ? 1 : 0 };
        return ReadProjection<NativeSense, LexicalSense>(handle, "lp_engine_lexical_senses",
            "lp_engine_senses_free", &query, snapshot, ct, static row => row.Read());
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeEdge
    {
        public NativeLabel source, relation, target, claim;
        public TrajectoryMask mask;
        public double rating, deviation, volatility, confidence, cost, completeWeight;
        public long matches, witnesses;
        public int hops, parent;
        public short tier;
        public byte hasPath, forward, refuted, truncated;

        public readonly EvidenceEdge Read() => new(source.Read(), relation.Read(), target.Read(),
            claim.Read() ?? throw new InvalidDataException("Missing selected claim."), hasPath != 0 ? mask : null,
            rating, deviation, volatility, confidence, cost, completeWeight, matches, witnesses, hops, parent,
            tier, forward != 0, refuted != 0, truncated != 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePlayer
    {
        public NativeLabel name, digits, title;
        public lp_id fide;
        public long games, total;
        public byte registered, truncated;

        public readonly RosterPlayer Read() => new(
            name.Read() ?? throw new InvalidDataException("Missing player name."),
            digits.text == null ? null : Hash128.FromNative(fide), digits.Read(), title.Read(),
            games, total, registered != 0, truncated != 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeLeaders
    {
        public lp_id* predicates;
        public TrajectoryMask* required;
        public long minimum;
        public int count, limit, offset, byMatches;
        public short tier;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeWalk
    {
        public lp_id seed;
        public lp_id* relations;
        public double hopTax;
        public int count, depth, breadth, limit, directed;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeWeb
    {
        public lp_id seed, member, trajectory;
        public double hopTax;
        public int hops, fanout, maxNodes;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRoster
    {
        public lp_id* keys, fide;
        public short* tiers;
        public int* bits;
        public TrajectoryMask* required;
        public long* hilbert;
        public int nkeys, ntiers, nbits, limit, offset, capacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeSource { public lp_id source; public int limit; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeBands { public int* bands; public byte* language; public int count, perBand; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeBandRow
    {
        public lp_id claim;
        public nint name, parts, trajectory;
        public double confidence;
        public long witnesses;
        public int band;
        private static string Text(nint p) => Marshal.PtrToStringUTF8(p) ??
            throw new InvalidDataException("Missing named leaderboard field.");
        public readonly NamedLeader Read() => new(band, Text(name), Hash128.FromNative(claim).ToHex(),
            Text(parts), confidence, witnesses, Text(trajectory));
    }

    internal static NamedLeader[] BandLeaders(nint handle, int[] bands, int perBand, string? language,
        string? snapshot, CancellationToken ct)
    {
        if (bands is not { Length: > 0 } || bands.Any(x => x < 0))
            throw new ArgumentException("At least one nonnegative band is required.", nameof(bands));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(perBand);
        int[] ordered = bands.Distinct().Order().ToArray();
        fixed (int* keys = ordered)
        fixed (byte* lang = NativeStringArgument(string.IsNullOrWhiteSpace(language) ? null : language.Trim()))
        {
            NativeBands query = new() { bands = keys, language = lang, count = ordered.Length, perBand = perBand };
            return ReadProjection<NativeBandRow, NamedLeader>(handle, "lp_engine_band_leaders",
                "lp_engine_band_leaders_free", &query, snapshot, ct, static row => row.Read());
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeAttribution { public lp_id* claims; public int count; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeHealth { public long registrations; public int ready, mask; }

    internal static EvidenceEdge[] SourceRoster(nint handle, Hash128 source, int limit, string? snapshot,
        CancellationToken ct)
    {
        NativeSource query = new() { source = source.ToNative(), limit = limit };
        return Edges(handle, "lp_engine_source_roster", &query, snapshot, ct);
    }

    internal static EngineWitnessShare[] WitnessAttributionBp(nint handle, Hash128[] claims, string? snapshot,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(claims);
        fixed (lp_id* ids = OptionalKeys(claims))
        {
            NativeAttribution query = new() { claims = ids, count = claims.Length };
            return ReadProjection<LpEngineWitnessShare, EngineWitnessShare>(handle, "lp_engine_witness_attribution_bp",
                "lp_engine_witness_shares_free", &query, snapshot, ct, static row =>
                    new(Hash128.FromNative(row.witness), row.trust, row.fisher_info, row.games, row.share_bp));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeInventory
    {
        public nint fingerprint, estateJson;
        public int entities, standings;
    }

    internal static SubstrateInventory Inventory(nint handle, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var read = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int>, nint, NativeInventory*, byte*, nuint, int>)
            NativeLibrary.GetExport(EnsureLoaded(), "lp_engine_inventory");
        var release = (delegate* unmanaged[Cdecl]<NativeInventory*, void>)
            NativeLibrary.GetExport(Handle.Value, "lp_engine_inventory_free");
        NativeInventory result = default;
        byte* error = stackalloc byte[512];
        var token = GCHandle.Alloc(ct);
        try
        {
            int rc = read(handle, &IsCancelled, GCHandle.ToIntPtr(token), &result, error, 512);
            ct.ThrowIfCancellationRequested();
            if (rc != 0) throw new IOException(ReadFixedUtf8(error, 512));
            return new(Marshal.PtrToStringUTF8(result.fingerprint) ?? throw new InvalidDataException("Missing fingerprint."),
                result.entities != 0, result.standings != 0,
                Marshal.PtrToStringUTF8(result.estateJson) ?? throw new InvalidDataException("Missing substrate counts."));
        }
        finally { release(&result); token.Free(); }
    }

    internal static EngineHealth Health(nint handle, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var read = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int>, nint, NativeHealth*, byte*, nuint, int>)
            NativeLibrary.GetExport(EnsureLoaded(), "lp_engine_health");
        NativeHealth result = default;
        byte* error = stackalloc byte[512];
        var token = GCHandle.Alloc(ct);
        try
        {
            int rc = read(handle, &IsCancelled, GCHandle.ToIntPtr(token), &result, error, 512);
            ct.ThrowIfCancellationRequested();
            if (rc != 0) throw new IOException(ReadFixedUtf8(error, 512));
            return new(result.registrations, result.ready != 0, result.mask != 0, PoolStatus(handle));
        }
        finally { token.Free(); }
    }

    // A null pointer asks for all rows. Preserve the non-null empty set.
    private static lp_id[]? OptionalKeys(Hash128[]? ids) =>
        ids is null ? null : ids.Length == 0 ? new lp_id[1] : Array.ConvertAll(ids, x => x.ToNative());

    private static T[] ReadProjection<TNative, T>(nint handle, string symbol, string freeSymbol, void* query,
        string? snapshot, CancellationToken ct, Func<TNative, T> project) where TNative : unmanaged
    {
        ct.ThrowIfCancellationRequested();
        EnsureLoaded();
        var read = (delegate* unmanaged[Cdecl]<nint, void*, byte*, LpEngineAuthorityScope*,
            delegate* unmanaged[Cdecl]<nint, int>, nint, void**, int*, byte*, nuint, int>)
            NativeLibrary.GetExport(Handle.Value, symbol);
        var release = (delegate* unmanaged[Cdecl]<void*, int, void>)NativeLibrary.GetExport(Handle.Value, freeSymbol);
        void* page = null;
        int count = 0;
        byte* error = stackalloc byte[512];
        var token = GCHandle.Alloc(ct);
        try
        {
            fixed (byte* snap = NativeStringArgument(snapshot))
            {
                int rc = read(handle, query, snap, null, &IsCancelled, GCHandle.ToIntPtr(token), &page, &count, error, 512);
                ct.ThrowIfCancellationRequested();
                if (rc != 0) throw new IOException(ReadFixedUtf8(error, 512));
            }
            if (count < 0 || (page == null && count != 0)) throw new InvalidDataException("Invalid projection page.");
            T[] result = new T[count];
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                result[i] = project(((TNative*)page)[i]);
            }
            return result;
        }
        finally
        {
            token.Free();
            release(page, count);
        }
    }

    private static EvidenceEdge[] Edges(nint handle, string symbol, void* query, string? snapshot, CancellationToken ct) =>
        ReadProjection<NativeEdge, EvidenceEdge>(handle, symbol, "lp_engine_edges_free", query,
            snapshot, ct, static x => x.Read());

    internal static EvidenceEdge[] Leaderboard(nint handle, LeaderQuery q, string? snapshot, CancellationToken ct)
    {
        var mask = q.Required.GetValueOrDefault();
        fixed (lp_id* ids = OptionalKeys(q.Predicates))
        {
            NativeLeaders query = new() { predicates = ids, required = q.Required.HasValue ? &mask : null,
                minimum = q.Minimum, count = q.Predicates?.Length ?? 0, limit = q.Limit, offset = q.Offset,
                byMatches = q.ByMatches ? 1 : 0, tier = q.Tier ?? -1 };
            return Edges(handle, "lp_engine_leaderboard", &query, snapshot, ct);
        }
    }

    internal static EvidenceEdge[] GraphWalk(nint handle, WalkQuery q, string? snapshot, CancellationToken ct)
    {
        fixed (lp_id* ids = OptionalKeys(q.Relations))
        {
            NativeWalk query = new() { seed = q.Seed.ToNative(), relations = ids, count = q.Relations?.Length ?? 0,
                hopTax = q.HopTax, depth = q.Depth, breadth = q.Breadth, limit = q.Limit, directed = q.Directed ? 1 : 0 };
            return Edges(handle, "lp_engine_graph_walk", &query, snapshot, ct);
        }
    }

    private static NativeWeb NativeWebQuery(WebQuery q) => new() { seed = q.Seed.ToNative(), member = q.Member.ToNative(),
            trajectory = q.Trajectory.ToNative(), hopTax = q.HopTax, hops = q.Hops, fanout = q.Fanout,
            maxNodes = q.MaxNodes };
    internal static EvidenceEdge[] EntityWeb(nint handle, WebQuery q, string? snapshot, CancellationToken ct)
    {
        NativeWeb query = NativeWebQuery(q);
        return Edges(handle, "lp_engine_entity_web", &query, snapshot, ct);
    }

    internal static RosterPlayer[] ChessPlayers(nint handle, PlayerQuery q, string? snapshot, CancellationToken ct)
    {
        var mask = q.Required.GetValueOrDefault();
        var fide = q.Fide.GetValueOrDefault().ToNative();
        long* bounds = stackalloc long[2];
        if (q.Hilbert is { } range) { bounds[0] = range.Lo; bounds[1] = range.Hi; }
        fixed (lp_id* keys = OptionalKeys(q.Keys))
        fixed (short* tiers = q.Tiers)
        fixed (int* bits = q.Bits)
        {
            NativeRoster query = new() { keys = keys, fide = q.Fide.HasValue ? &fide : null,
                tiers = tiers, bits = bits, required = q.Required.HasValue ? &mask : null,
                hilbert = q.Hilbert.HasValue ? bounds : null, nkeys = q.Keys?.Length ?? 0,
                ntiers = q.Tiers?.Length ?? 0, nbits = q.Bits?.Length ?? 0,
                limit = q.Limit, offset = q.Offset, capacity = q.Capacity };
            return ReadProjection<NativePlayer, RosterPlayer>(handle, "lp_engine_chess_players",
                "lp_engine_chess_players_free", &query, snapshot, ct, static x => x.Read());
        }
    }
}
