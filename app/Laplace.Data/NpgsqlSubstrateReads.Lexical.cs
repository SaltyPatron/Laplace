using System.Collections.Concurrent;
using Laplace.Engine.Core;
using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

public static partial class NpgsqlSubstrateReads
{
    private static readonly string[] TaxonomyUpRelations =
    [
        "hypernym",
        "instance_hypernym",
        "subclass of",
        "instance of",
        "IS_A",
    ];

    private static readonly string[] TaxonomyDownRelations =
    [
        "hyponym",
        "instance_hyponym",
    ];

    private static readonly string[] SenseDefinitionRelations =
    [
        "definition",
        "definition of the synset",
        "standard definition of the synset in the ILI",
        "English definition",
        "synset gloss",
        "skos:definition",
    ];

    public readonly record struct TaxonomyTreeRow(
        string Dir, int Ord, string IdHex, string Label, decimal? EffMu);

    public static Task<IReadOnlyList<TaxonomyTreeRow>> TaxonomyTreeAsync(
        NpgsqlDataSource dataSource, byte[] id, int depth, int childLimit,
        CancellationToken ct, NpgsqlRead.ErrorTranslator? onError = null, bool oneDirection = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(depth);
        ArgumentOutOfRangeException.ThrowIfNegative(childLimit);
        // The SQL result includes self and balances two directions. A caller
        // filtering one direction needs room for the other half before filtering.
        int maxNodes = checked(1 + (oneDirection ? 2 : 1) * childLimit);

        const string sql = """
            SELECT t.direction,
                   t.depth,
                   encode(t.child, 'hex'),
                   coalesce(t.child_label, encode(t.child, 'hex')),
                   t.confidence::numeric
            FROM public.laplace_taxonomy_tree($1::bytea, $2::text[], $3::text[], $4::int4, $5::int4, $6::int4) t
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new TaxonomyTreeRow(
                r.GetString(0), r.GetInt32(1), r.GetString(2),
                r.IsDBNull(3) ? "" : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetDecimal(4)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = TaxonomyUpRelations });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = TaxonomyDownRelations });
                p.AddWithValue(depth);
                p.AddWithValue(maxNodes);
                p.AddWithValue(160);
            }, ct: ct, label: "taxonomy_tree", onError: onError);
    }

    public static Task<byte[]?> ResolveRefAsync(
        NpgsqlDataSource dataSource, string reference, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null) =>
        NpgsqlRead.ExecuteScalarAsync<byte[]>(
            dataSource,
            "SELECT public.laplace_resolve_ref($1)",
            p => p.AddWithValue(reference),
            ct: ct, label: "resolve_ref", onError: onError);

    public readonly record struct ConceptMemberRow(
        string IdHex, string Kind, string Label, decimal EffMu, long Witnesses);

    public static Task<IReadOnlyList<ConceptMemberRow>> ConceptMembersAsync(
        NpgsqlConnection conn, byte[] id, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT encode(subject_id, 'hex'),
                   coalesce(relation_label, 'member'),
                   coalesce(subject_label, encode(subject_id, 'hex')),
                   confidence::numeric,
                   witnesses
            FROM public.laplace_entity_claims(ARRAY[$1::bytea], 2::smallint, $2, false, false, 160)
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new ConceptMemberRow(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetInt64(4)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue(limit);
            }, ct: ct, label: "concept_members", onError: onError);
    }

    public readonly record struct ConceptPeerRow(
        string Peer, string Kind, double? Strength, string PeerIdHex,
        string? RelationIdHex, short Route);

    public static Task<IReadOnlyList<ConceptPeerRow>> ConceptPeersAsync(
        NpgsqlConnection conn, byte[] id, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT coalesce(public.laplace_label_text(public.blake3_send(c.entity), false), encode(public.blake3_send(c.entity), 'hex')),
                   coalesce(public.laplace_label_text(public.blake3_send(c.rel), false), 'peer'),
                   public.laplace_confidence(c.rating, c.deviation, 2::double precision),
                   encode(public.blake3_send(c.entity), 'hex'),
                   encode(public.blake3_send(c.rel), 'hex'), c.route
            FROM public.laplace_couple(ARRAY[public.blake3_from_bytea($1)], -1::bigint,
                '{}'::public.blake3[], 0::smallint, 0.0, 0,
                NULL::public.blake3[], 2::double precision, NULL::public.blake3,
                NULL::smallint, NULL::smallint, NULL::smallint[], NULL::smallint[]) c
            ORDER BY 3 DESC NULLS LAST, c.entity, c.route, c.rel
            LIMIT CASE WHEN $2 < 0 THEN NULL ELSE $2 END
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new ConceptPeerRow(
                r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetDouble(2),
                r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetInt16(5)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.AddWithValue(limit);
            }, ct: ct, label: "concept_peers", onError: onError);
    }

    public readonly record struct WordPeerIdRow(byte[] WordId, byte[] PeerId, double Strength);

    public static Task<IReadOnlyList<WordPeerIdRow>> WordPeerIdsBatchAsync(
        NpgsqlConnection conn, byte[][] wordIds, int limitPerWord, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        if (wordIds.Length == 0)
            return Task.FromResult<IReadOnlyList<WordPeerIdRow>>(Array.Empty<WordPeerIdRow>());

        const string sql = """
            SELECT ($1::bytea[])[c.occ],
                   public.blake3_send(c.entity),
                   public.laplace_confidence(c.rating, c.deviation, 2)
            FROM public.laplace_couple(
                ARRAY(SELECT public.blake3_from_bytea(u) FROM unnest($1::bytea[]) AS u),
                $2::integer::bigint, '{}'::public.blake3[], -1::smallint, 0.0, 0,
                NULL::public.blake3[], 2::double precision, NULL::public.blake3,
                NULL::smallint, NULL::smallint, NULL::smallint[], NULL::smallint[]) c
            WHERE c.route = 0
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new WordPeerIdRow((byte[])r[0], (byte[])r[1], r.GetDouble(2)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = wordIds });
                p.AddWithValue(limitPerWord);
            }, ct: ct, label: "word_peer_ids_batch", onError: onError);
    }

    private static readonly ConcurrentDictionary<Hash128, Hash128[]> SemanticPeerCache = new();

    public static async Task<IReadOnlyDictionary<Hash128, Hash128[]>?> ResolveSemanticPeersAsync(
        NpgsqlDataSource? dataSource, IEnumerable<Hash128> wordIds,
        CancellationToken ct = default, int limitPerWord = 24)
    {
        ct.ThrowIfCancellationRequested();
        if (dataSource is null) return null;

        var result = new Dictionary<Hash128, Hash128[]>();
        var missing = new List<Hash128>();
        foreach (var wid in wordIds)
        {
            if (wid == default) continue;
            if (SemanticPeerCache.TryGetValue(wid, out var cached))
            {
                if (cached.Length > 0) result[wid] = cached;
            }
            else
            {
                missing.Add(wid);
            }
        }

        if (missing.Count > 0)
        {
            await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            var queryBytes = missing.Select(static id => id.ToBytes()).ToArray();
            var rows = await WordPeerIdsBatchAsync(conn, queryBytes, limitPerWord, ct).ConfigureAwait(false);
            var grouped = new Dictionary<Hash128, List<Hash128>>(missing.Count);
            foreach (var m in missing) grouped[m] = [];
            foreach (var row in rows)
            {
                if (row.WordId is { Length: 16 } && row.PeerId is { Length: 16 })
                {
                    var wid = Hash128.FromBytes(row.WordId);
                    var pid = Hash128.FromBytes(row.PeerId);
                    if (grouped.TryGetValue(wid, out var list)) list.Add(pid);
                }
            }
            if (SemanticPeerCache.Count >= 4096) SemanticPeerCache.Clear();
            foreach (var (wid, peers) in grouped)
            {
                var distinct = peers.Distinct().ToArray();
                SemanticPeerCache.TryAdd(wid, distinct);
                if (distinct.Length > 0) result[wid] = distinct;
            }
        }
        return result;
    }

    public readonly record struct MatchupSenseRow(
        string SenseIdHex, string SynsetIdHex, string SynsetLabel, decimal EffMu, long Witnesses);

    public static Task<IReadOnlyList<MatchupSenseRow>> SensesAsync(
        NpgsqlConnection conn, byte[] id, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT encode(s.sense, 'hex'),
                   encode(s.synset, 'hex'),
                   s.synset_label,
                   s.confidence::numeric,
                   s.witnesses
            FROM public.laplace_lexical_senses($1::bytea, $2::text[], $3::int4) s
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new MatchupSenseRow(r.GetString(0), r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetInt64(4)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = id });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = SenseDefinitionRelations });
                p.AddWithValue(int.MaxValue);
            }, ct: ct, label: "senses", onError: onError);
    }

    public readonly record struct TranslationRow(
        string Translation, string Language, decimal EffMu, long Witnesses);

    public static Task<IReadOnlyList<TranslationRow>> TranslationsAsync(
        NpgsqlDataSource dataSource, string term, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            SELECT t.translation,
                   t.language,
                   t.confidence::numeric,
                   t.witnesses
            FROM public.laplace_lexical_translations($1::text, $2::int4) t
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new TranslationRow(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? 0.5m : r.GetDecimal(2), r.GetInt64(3)),
            p =>
            {
                p.AddWithValue(term);
                p.AddWithValue(limit);
            }, ct: ct, label: "translations", onError: onError);
    }
}
