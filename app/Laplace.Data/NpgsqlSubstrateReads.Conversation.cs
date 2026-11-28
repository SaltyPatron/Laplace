using Npgsql;
using NpgsqlTypes;

namespace Laplace.Data;

public static partial class NpgsqlSubstrateReads
{
    public readonly record struct ConverseReplyRow(string Reply, decimal? EffMu, long? Witnesses);

    private static ConverseReplyRow MapConverseReply(NpgsqlDataReader r) => new(
        r.IsDBNull(0) ? "" : r.GetString(0),
        r.IsDBNull(1) ? null : r.GetDecimal(1),
        r.IsDBNull(2) ? null : r.GetInt64(2));

    public static Task<IReadOnlyList<ConverseReplyRow>> RecallSessionAsync(
        NpgsqlConnection conn, string prompt, byte[]? session, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            WITH anchor AS (
                SELECT public.laplace_resolve_ref($1) AS tid
            ),
            coupled AS MATERIALIZED (
                SELECT c.entity, c.via, c.rating, c.deviation
                FROM anchor a,
                     public.laplace_couple(ARRAY[public.blake3_from_bytea(a.tid)], 32::bigint, '{}'::public.blake3[], 0::smallint, 0.0, 24) c
                WHERE a.tid IS NOT NULL
            ),
            standings AS MATERIALIZED (
                SELECT s.claim, s.matches
                FROM public.laplace_standings(ARRAY(SELECT DISTINCT via FROM coupled WHERE via IS NOT NULL)) s
            )
            SELECT coalesce(public.laplace_label_text(public.blake3_send(c.entity), false), encode(public.blake3_send(c.entity), 'hex')),
                   public.laplace_confidence(c.rating, c.deviation, 2)::numeric,
                   coalesce(s.matches, 1)::bigint
            FROM coupled c
            LEFT JOIN standings s ON s.claim = c.via
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql, MapConverseReply,
            p => p.AddWithValue(prompt),
            ct: ct, label: "recall_session", onError: onError);
    }

    public static async Task<IReadOnlyList<ConverseReplyRow>> RecallSessionAsync(
        NpgsqlDataSource dataSource, string prompt, byte[]? session, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        return await RecallSessionAsync(conn, prompt, session, ct, onError).ConfigureAwait(false);
    }

    private sealed record RelationBandDefinition(int Band, string Name, double Rank, string[] Predicates);

    private static readonly RelationBandDefinition[] GovernedBands =
    [
        new(1, "definition", 1.0, [
            "definition",
            "definition of the synset",
            "standard definition of the synset in the ILI",
            "English definition",
            "example",
            "example usage",
        ]),
        new(2, "taxonomy", 0.95, [
            "hypernym",
            "instance_hypernym",
            "hyponym",
            "instance_hyponym",
            "subclass of",
            "instance of",
            "IS_A",
        ]),
        new(3, "lexical", 0.90, [
            "lexical sense",
            "reference",
            "other form",
            "synonym",
            "similar",
            "antonym",
            "also",
            "derivation",
            "pertainym",
        ]),
        new(4, "part_whole", 0.85, [
            "meronym",
            "holonym",
            "mero_part",
            "holo_part",
            "mero_member",
            "holo_member",
            "mero_substance",
            "holo_substance",
            "PART_OF",
            "HAS_A",
        ]),
        new(5, "language_code", 0.80, [
            "Part1",
            "Part2b",
            "Part2t",
            "variety of language",
            "pronunciation",
            "pronunciation of a form",
            "emoji name",
            "CLDR short name of sequence",
        ]),
    ];

    private static string[]? ResolveBandPredicates(int[]? bands)
    {
        if (bands is null || bands.Length == 0)
            return null;

        var preds = new List<string>();
        foreach (var b in bands)
        {
            var match = Array.Find(GovernedBands, def => def.Band == b);
            if (match is null)
                throw new ArgumentException($"Unknown relation band {b}. Valid bands are 1..5.", nameof(bands));
            preds.AddRange(match.Predicates);
        }
        return [.. preds.Distinct(StringComparer.Ordinal)];
    }

    public static Task<IReadOnlyList<ConverseReplyRow>> RecallIntentAsync(
        NpgsqlDataSource dataSource, string shape, byte[] topic, byte[]? topic2,
        string? relationType, string? lang, byte[][]? contextIds, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        string normalized = (shape ?? string.Empty).Trim().ToLowerInvariant();
        string? rel = string.IsNullOrWhiteSpace(relationType) ? null : relationType.Trim();
        string? langTrimmed = string.IsNullOrWhiteSpace(lang) ? null : lang.Trim();
        byte[][]? ctx = contextIds is { Length: > 0 } ? contextIds : null;

        return normalized switch
        {
            "define" => RecallDefineAsync(dataSource, topic, langTrimmed, ctx, ct, onError),
            "describe" => RecallDescribeAsync(dataSource, topic, langTrimmed, ctx, ct, onError),
            "what_is" => RecallWhatIsAsync(dataSource, topic, langTrimmed, ctx, ct, onError),
            "is_a" => topic2 is not null
                ? RecallIsAAsync(dataSource, topic, topic2, ct, onError)
                : throw new ArgumentException("Shape 'is_a' requires topic2.", nameof(topic2)),
            "related" => rel is not null
                ? RecallRelatedAsync(dataSource, topic, topic2, rel, langTrimmed, ctx, ct, onError)
                : throw new ArgumentException("Shape 'related' requires relation_type.", nameof(relationType)),
            "reason" => topic2 is not null
                ? RecallReasonAsync(dataSource, topic, topic2, rel, ct, onError)
                : throw new ArgumentException("Shape 'reason' requires topic2.", nameof(topic2)),
            "walk" => RecallWalkAsync(dataSource, topic, rel, ctx, ct, onError),
            "complete" => RecallCompleteAsync(dataSource, topic, ctx, ct, onError),
            _ => throw new ArgumentException($"unknown shape '{shape}'", nameof(shape)),
        };
    }

    private static readonly string[] DefinitionRelations =
    [
        "definition",
        "definition of the synset",
        "standard definition of the synset in the ILI",
        "English definition",
        "synset gloss",
        "skos:definition",
    ];

    private static readonly string[] HypernymRelations =
    [
        "hypernym",
        "instance_hypernym",
        "subclass of",
        "instance of",
        "IS_A",
    ];

    private static readonly string[] IsADstBridgeRelations =
    [
        "definition",
        "definition of the synset",
        "standard definition of the synset in the ILI",
        "English definition",
        "synset gloss",
        "skos:definition",
        "hypernym",
        "instance_hypernym",
        "hyponym",
        "instance_hyponym",
        "subclass of",
        "instance of",
        "IS_A",
        "lexical sense",
        "sense",
        "reference",
    ];

    private static readonly string[] DefaultReasonBridgeRelations =
    [
        "hypernym",
        "hyponym",
        "instance_hypernym",
        "instance_hyponym",
        "subclass of",
        "instance of",
        "IS_A",
        "synonym",
        "antonym",
        "similar",
        "also",
    ];

    private static Task<IReadOnlyList<ConverseReplyRow>> RecallDefineAsync(
        NpgsqlDataSource dataSource, byte[] topic, string? lang, byte[][]? contextIds,
        CancellationToken ct, NpgsqlRead.ErrorTranslator? onError)
    {
        if (lang is null && contextIds is null)
        {
            const string fastSql = """
                SELECT reply, eff_mu, witnesses
                FROM (
                    SELECT DISTINCT ON (r.target_label)
                           r.target_label AS reply,
                           r.confidence::numeric AS eff_mu,
                           r.matches AS witnesses
                    FROM public.laplace_lexical_resolve($1::bytea, $2::text[], 80, 0) r
                    WHERE r.target_label IS NOT NULL AND r.target_label <> ''
                    ORDER BY r.target_label, r.confidence DESC NULLS LAST, r.matches DESC, r.hop ASC
                ) dedup
                ORDER BY eff_mu DESC NULLS LAST, witnesses DESC NULLS LAST
                LIMIT 40
                """;
            return NpgsqlRead.ReadRowsAsync(dataSource, fastSql, MapConverseReply,
                p =>
                {
                    p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                    p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = DefinitionRelations });
                }, ct: ct, label: "recall_intent_define", onError: onError);
        }

        const string sql = """
            WITH resolved AS MATERIALIZED (
                SELECT r.hop,
                       r.subject,
                       r.target,
                       r.via_claim,
                       coalesce(r.target_label, encode(r.target, 'hex')) AS reply,
                       r.confidence::numeric AS eff_mu,
                       r.matches AS witnesses
                FROM public.laplace_lexical_resolve($1::bytea, $2::text[], 80, 0) r
                WHERE coalesce(r.target_label, '') <> ''
            ),
            lang_codes AS MATERIALIZED (
                SELECT public.laplace_text_id($3) AS id
                WHERE $3 IS NOT NULL
                UNION
                SELECT CASE WHEN pts[1] = public.laplace_text_id($3) THEN pts[cardinality(pts)] ELSE pts[1] END
                FROM public.laplace_claims_each(
                    ARRAY[public.laplace_text_id($3)], 16::bigint, ARRAY[public.laplace_bank_bit('kind','claim')], '{}'::public.blake3[], 3::smallint,
                    ARRAY[public.laplace_text_id('Part1'), public.laplace_text_id('Part2b'), public.laplace_text_id('Part2t')]) c,
                     LATERAL (SELECT public.laplace_parts(c.path) AS pts) p
                WHERE $3 IS NOT NULL AND cardinality(pts) = 3
            ),
            ctx_coupled AS MATERIALIZED (
                SELECT c.entity, count(*)::double precision AS hits
                FROM public.laplace_couple(
                    ARRAY(SELECT public.blake3_from_bytea(x) FROM unnest(coalesce($4::bytea[], ARRAY[]::bytea[])) AS u(x)),
                    32::bigint, '{}'::public.blake3[], 0::smallint, 0.0, 64) c
                WHERE $4 IS NOT NULL AND cardinality($4) > 0
                GROUP BY c.entity
            ),
            filtered AS (
                SELECT r.reply,
                       r.eff_mu,
                       r.witnesses,
                       coalesce(cx1.hits, 0.0) + coalesce(cx2.hits, 0.0) AS boost
                FROM resolved r
                LEFT JOIN ctx_coupled cx1 ON cx1.entity = public.blake3_from_bytea(r.subject)
                LEFT JOIN ctx_coupled cx2 ON cx2.entity = public.blake3_from_bytea(r.target)
                WHERE $3 IS NULL
                   OR r.hop = 1
                   OR (
                       r.via_claim IS NOT NULL
                       AND EXISTS (
                           SELECT 1
                           FROM public.laplace_physicalities(ARRAY[public.blake3_from_bytea(r.via_claim)]) vc
                           CROSS JOIN LATERAL (SELECT public.laplace_parts(vc.path) AS vpts) vp
                           CROSS JOIN LATERAL unnest(ARRAY[vp.vpts[1], vp.vpts[cardinality(vp.vpts)]]) AS cand(sid)
                           JOIN public.laplace_physicalities(ARRAY[cand.sid]) sp ON sp.entity = cand.sid
                           CROSS JOIN LATERAL (SELECT public.laplace_parts(sp.path) AS spts) spp
                           WHERE cardinality(spp.spts) >= 2
                             AND spp.spts[2] = ANY(ARRAY(SELECT id FROM lang_codes))
                       )
                   )
            ),
            combined AS (
                SELECT DISTINCT ON (reply) reply, eff_mu, witnesses, boost
                FROM filtered
                ORDER BY reply, boost DESC, eff_mu DESC NULLS LAST, witnesses DESC NULLS LAST
            )
            SELECT reply, eff_mu, witnesses
            FROM combined
            ORDER BY boost DESC, eff_mu DESC NULLS LAST, witnesses DESC NULLS LAST
            LIMIT 40
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql, MapConverseReply,
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = DefinitionRelations });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)lang ?? DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = (object?)contextIds ?? DBNull.Value });
            }, ct: ct, label: "recall_intent_define", onError: onError);
    }

    private static Task<IReadOnlyList<ConverseReplyRow>> RecallDescribeAsync(
        NpgsqlDataSource dataSource, byte[] topic, string? lang, byte[][]? contextIds,
        CancellationToken ct, NpgsqlRead.ErrorTranslator? onError)
    {
        const string sql = """
            WITH lang_codes AS MATERIALIZED (
                SELECT public.laplace_text_id($3) AS id
                WHERE $3 IS NOT NULL
                UNION
                SELECT CASE WHEN pts[1] = public.laplace_text_id($3) THEN pts[cardinality(pts)] ELSE pts[1] END
                FROM public.laplace_claims_each(
                    ARRAY[public.laplace_text_id($3)], 16::bigint, ARRAY[public.laplace_bank_bit('kind','claim')], '{}'::public.blake3[], 3::smallint,
                    ARRAY[public.laplace_text_id('Part1'), public.laplace_text_id('Part2b'), public.laplace_text_id('Part2t')]) c,
                     LATERAL (SELECT public.laplace_parts(c.path) AS pts) p
                WHERE $3 IS NOT NULL AND cardinality(pts) = 3
            ),
            ctx_coupled AS MATERIALIZED (
                SELECT c.entity, count(*)::double precision AS hits
                FROM public.laplace_couple(
                    ARRAY(SELECT public.blake3_from_bytea(x) FROM unnest(coalesce($4::bytea[], ARRAY[]::bytea[])) AS u(x)),
                    32::bigint, '{}'::public.blake3[], 0::smallint, 0.0, 64) c
                WHERE $4 IS NOT NULL AND cardinality($4) > 0
                GROUP BY c.entity
            ),
            defs AS (
                SELECT coalesce(r.target_label, encode(r.target, 'hex')) AS reply,
                       r.confidence::numeric AS eff_mu,
                       r.matches AS witnesses,
                       1.0::double precision + coalesce(cx.hits, 0.0) AS boost
                FROM public.laplace_lexical_resolve($1::bytea, $2::text[], 40, 0) r
                LEFT JOIN ctx_coupled cx ON cx.entity = public.blake3_from_bytea(r.subject)
                WHERE coalesce(r.target_label, '') <> ''
                  AND (
                      $3 IS NULL
                      OR r.hop = 1
                      OR (
                          r.via_claim IS NOT NULL
                          AND EXISTS (
                              SELECT 1
                              FROM public.laplace_physicalities(ARRAY[public.blake3_from_bytea(r.via_claim)]) vc
                              CROSS JOIN LATERAL (SELECT public.laplace_parts(vc.path) AS vpts) vp
                              CROSS JOIN LATERAL unnest(ARRAY[vp.vpts[1], vp.vpts[cardinality(vp.vpts)]]) AS cand(sid)
                              JOIN public.laplace_physicalities(ARRAY[cand.sid]) sp ON sp.entity = cand.sid
                              CROSS JOIN LATERAL (SELECT public.laplace_parts(sp.path) AS spts) spp
                              WHERE cardinality(spp.spts) >= 2
                                AND spp.spts[2] = ANY(ARRAY(SELECT id FROM lang_codes))
                          )
                      )
                  )
            ),
            direct AS (
                SELECT CASE
                           WHEN cardinality(p.pts) >= 3 THEN
                               coalesce(public.laplace_label_text(public.blake3_send(p.pts[2]), false), encode(public.blake3_send(p.pts[2]), 'hex'))
                               || ': ' ||
                               coalesce(public.laplace_label_text(public.blake3_send(p.pts[cardinality(p.pts)]), false), encode(public.blake3_send(p.pts[cardinality(p.pts)]), 'hex'))
                           ELSE coalesce(public.laplace_label_text(public.blake3_send(p.pts[cardinality(p.pts)]), false), encode(public.blake3_send(p.pts[cardinality(p.pts)]), 'hex'))
                       END AS reply,
                       public.laplace_confidence(c.rating, c.deviation, 2::double precision)::numeric AS eff_mu,
                       c.matches AS witnesses,
                       coalesce(cx.hits, 0.0) AS boost
                FROM public.laplace_claims_each(
                    ARRAY[public.blake3_from_bytea($1)], 40::bigint, ARRAY[public.laplace_bank_bit('kind','claim')], '{}'::public.blake3[], 1::smallint) c
                CROSS JOIN LATERAL (SELECT public.laplace_parts(c.path) AS pts) p
                LEFT JOIN ctx_coupled cx ON cx.entity = p.pts[cardinality(p.pts)]
                WHERE cardinality(p.pts) >= 2
                  AND (
                    cardinality(p.pts) < 3
                    OR coalesce(public.laplace_label_text(public.blake3_send(p.pts[2]), false), '') !~*
                       '^\s*$|^upos$|^xpos$|^lexfile$|^deprel$|^part[ _]of[ _]speech( annotation)?$|^grammatical property category$|^variety of language$|^type of pointer that lemma|^HAS[ _]SENSE[ _]FREQUENCY$|^sense[ _]key$|^I hold$'
                  )
                  AND coalesce(public.laplace_label_text(public.blake3_send(p.pts[cardinality(p.pts)]), false), '') !~ '^I hold "'
            ),
            combined AS (
                SELECT DISTINCT ON (reply) reply, eff_mu, witnesses, boost
                FROM (SELECT * FROM defs UNION ALL SELECT * FROM direct) u
                ORDER BY reply, boost DESC, eff_mu DESC NULLS LAST, witnesses DESC NULLS LAST
            )
            SELECT reply, eff_mu, witnesses
            FROM combined
            ORDER BY boost DESC, eff_mu DESC NULLS LAST, witnesses DESC NULLS LAST
            LIMIT 40
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql, MapConverseReply,
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = DefinitionRelations });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)lang ?? DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = (object?)contextIds ?? DBNull.Value });
            }, ct: ct, label: "recall_intent_describe", onError: onError);
    }

    private static Task<IReadOnlyList<ConverseReplyRow>> RecallWhatIsAsync(
        NpgsqlDataSource dataSource, byte[] topic, string? lang, byte[][]? contextIds,
        CancellationToken ct, NpgsqlRead.ErrorTranslator? onError)
    {
        if (lang is null && contextIds is null)
        {
            const string fastSql = """
                SELECT coalesce(
                           CASE WHEN t.child_label ~ '^i[0-9]+$' THEN (
                               SELECT string_agg(DISTINCT m.lbl, ', ')
                               FROM (
                                   SELECT coalesce(public.laplace_label_text(public.blake3_send(mp.pts[1]), false), '') AS lbl
                                   FROM public.laplace_claims_each(
                                       ARRAY[public.blake3_from_bytea(t.child)], 8::bigint, ARRAY[public.laplace_bank_bit('kind','claim')], '{}'::public.blake3[], 2::smallint,
                                       ARRAY[public.laplace_text_id('synset containing lemma')]) mc,
                                        LATERAL (SELECT public.laplace_parts(mc.path) AS pts) mp
                                   WHERE cardinality(mp.pts) = 3
                               ) m
                               WHERE m.lbl <> '' AND length(m.lbl) <= 64
                           ) END,
                           t.child_label,
                           encode(t.child, 'hex')
                       ) AS reply,
                       t.confidence::numeric AS eff_mu,
                       t.matches AS witnesses
                FROM public.laplace_taxonomy_tree($1::bytea, $2::text[], ARRAY[]::text[], 3, 41, 160) t
                WHERE t.direction = 'up'
                ORDER BY t.depth ASC, t.confidence DESC NULLS LAST, t.matches DESC
                LIMIT 40
                """;
            return NpgsqlRead.ReadRowsAsync(dataSource, fastSql, MapConverseReply,
                p =>
                {
                    p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                    p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = HypernymRelations });
                }, ct: ct, label: "recall_intent_what_is", onError: onError);
        }

        if (lang is null)
        {
            const string ctxSql = """
                WITH ctx_coupled AS MATERIALIZED (
                    SELECT c.entity, count(*)::double precision AS hits
                    FROM public.laplace_couple(
                        ARRAY(SELECT public.blake3_from_bytea(x) FROM unnest($3::bytea[]) AS u(x)),
                        32::bigint, '{}'::public.blake3[], 0::smallint, 0.0, 64) c
                    GROUP BY c.entity
                )
                SELECT coalesce(
                           CASE WHEN t.child_label ~ '^i[0-9]+$' THEN (
                               SELECT string_agg(DISTINCT m.lbl, ', ')
                               FROM (
                                   SELECT coalesce(public.laplace_label_text(public.blake3_send(mp.pts[1]), false), '') AS lbl
                                   FROM public.laplace_claims_each(
                                       ARRAY[public.blake3_from_bytea(t.child)], 8::bigint, ARRAY[public.laplace_bank_bit('kind','claim')], '{}'::public.blake3[], 2::smallint,
                                       ARRAY[public.laplace_text_id('synset containing lemma')]) mc,
                                        LATERAL (SELECT public.laplace_parts(mc.path) AS pts) mp
                                   WHERE cardinality(mp.pts) = 3
                               ) m
                               WHERE m.lbl <> '' AND length(m.lbl) <= 64
                           ) END,
                           t.child_label,
                           encode(t.child, 'hex')
                       ) AS reply,
                       t.confidence::numeric AS eff_mu,
                       t.matches AS witnesses
                FROM public.laplace_taxonomy_tree($1::bytea, $2::text[], ARRAY[]::text[], 3, 41, 160) t
                LEFT JOIN ctx_coupled cx ON cx.entity = public.blake3_from_bytea(t.child)
                WHERE t.direction = 'up'
                ORDER BY t.depth ASC, coalesce(cx.hits, 0.0) DESC, t.confidence DESC NULLS LAST, t.matches DESC
                LIMIT 40
                """;
            return NpgsqlRead.ReadRowsAsync(dataSource, ctxSql, MapConverseReply,
                p =>
                {
                    p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                    p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = HypernymRelations });
                    p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = contextIds! });
                }, ct: ct, label: "recall_intent_what_is", onError: onError);
        }

        const string sql = """
            WITH lang_codes AS MATERIALIZED (
                SELECT public.laplace_text_id($2) AS id
                UNION
                SELECT CASE WHEN pts[1] = public.laplace_text_id($2) THEN pts[cardinality(pts)] ELSE pts[1] END
                FROM public.laplace_claims_each(
                    ARRAY[public.laplace_text_id($2)], 16::bigint, ARRAY[public.laplace_bank_bit('kind','claim')], '{}'::public.blake3[], 3::smallint,
                    ARRAY[public.laplace_text_id('Part1'), public.laplace_text_id('Part2b'), public.laplace_text_id('Part2t')]) c,
                     LATERAL (SELECT public.laplace_parts(c.path) AS pts) p
                WHERE cardinality(pts) = 3
            ),
            ctx_coupled AS MATERIALIZED (
                SELECT c.entity, count(*)::double precision AS hits
                FROM public.laplace_couple(
                    ARRAY(SELECT public.blake3_from_bytea(x) FROM unnest(coalesce($3::bytea[], ARRAY[]::bytea[])) AS u(x)),
                    32::bigint, '{}'::public.blake3[], 0::smallint, 0.0, 64) c
                WHERE $3 IS NOT NULL AND cardinality($3) > 0
                GROUP BY c.entity
            ),
            senses AS MATERIALIZED (
                SELECT p.pts[cardinality(p.pts)] AS sense_id,
                       CASE WHEN sp.spts IS NOT NULL AND cardinality(sp.spts) >= 3 THEN sp.spts[cardinality(sp.spts)] END AS direct_synset_id
                FROM public.laplace_claims_each(
                    ARRAY[public.blake3_from_bytea($1)], 24::bigint, ARRAY[public.laplace_bank_bit('kind','claim')], '{}'::public.blake3[], 1::smallint,
                    ARRAY[public.laplace_text_id('lexical sense')]) c
                CROSS JOIN LATERAL (SELECT public.laplace_parts(c.path) AS pts) p
                LEFT JOIN public.laplace_physicalities(ARRAY[p.pts[cardinality(p.pts)]]) ph ON ph.entity = p.pts[cardinality(p.pts)]
                LEFT JOIN LATERAL (SELECT public.laplace_parts(ph.path) AS spts) sp ON true
                WHERE cardinality(p.pts) = 3
                  AND sp.spts IS NOT NULL AND cardinality(sp.spts) >= 2 AND sp.spts[2] = ANY(ARRAY(SELECT id FROM lang_codes))
            ),
            synsets AS MATERIALIZED (
                SELECT public.blake3_from_bytea($1) AS root_id
                UNION
                SELECT s.direct_synset_id FROM senses s WHERE s.direct_synset_id IS NOT NULL
                UNION
                SELECT p.pts[cardinality(p.pts)]
                FROM senses s,
                     public.laplace_claims_each(
                         ARRAY[s.sense_id], 4::bigint, ARRAY[public.laplace_bank_bit('kind','claim')], '{}'::public.blake3[], 1::smallint,
                         ARRAY[public.laplace_text_id('reference')]) c,
                     LATERAL (SELECT public.laplace_parts(c.path) AS pts) p
                WHERE cardinality(p.pts) = 3
                LIMIT 12
            )
            SELECT coalesce(
                       CASE WHEN t.child_label ~ '^i[0-9]+$' THEN (
                           SELECT string_agg(DISTINCT m.lbl, ', ')
                           FROM (
                               SELECT coalesce(public.laplace_label_text(public.blake3_send(mp.pts[1]), false), '') AS lbl
                               FROM public.laplace_claims_each(
                                   ARRAY[public.blake3_from_bytea(t.child)], 8::bigint, ARRAY[public.laplace_bank_bit('kind','claim')], '{}'::public.blake3[], 2::smallint,
                                   ARRAY[public.laplace_text_id('synset containing lemma')]) mc,
                                    LATERAL (SELECT public.laplace_parts(mc.path) AS pts) mp
                               WHERE cardinality(mp.pts) = 3
                           ) m
                           WHERE m.lbl <> '' AND length(m.lbl) <= 64
                       ) END,
                       t.child_label,
                       encode(t.child, 'hex')
                   ) AS reply,
                   max(t.confidence)::numeric AS eff_mu,
                   max(t.matches) AS witnesses
            FROM synsets sy
            CROSS JOIN LATERAL public.laplace_taxonomy_tree(public.blake3_send(sy.root_id), $4::text[], ARRAY[]::text[], 3, 25, 160) t
            LEFT JOIN ctx_coupled cx ON cx.entity = public.blake3_from_bytea(t.child)
            WHERE t.direction = 'up'
            GROUP BY t.child, t.child_label
            ORDER BY min(t.depth) ASC, max(coalesce(cx.hits, 0.0)) DESC, max(t.confidence) DESC NULLS LAST, max(t.matches) DESC
            LIMIT 40
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql, MapConverseReply,
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = lang });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = (object?)contextIds ?? DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = HypernymRelations });
            }, ct: ct, label: "recall_intent_what_is", onError: onError);
    }

    private static Task<IReadOnlyList<ConverseReplyRow>> RecallIsAAsync(
        NpgsqlDataSource dataSource, byte[] topic, byte[] topic2,
        CancellationToken ct, NpgsqlRead.ErrorTranslator? onError)
    {
        const string sql = """
            WITH RECURSIVE
            dst_lex AS MATERIALIZED (
                SELECT r.subject, r.target, r.relation_label
                FROM public.laplace_lexical_resolve($2::bytea, $4::text[], 64, 0) r
            ),
            dst_nodes AS MATERIALIZED (
                SELECT $2::bytea AS id
                UNION
                SELECT subject FROM dst_lex
                UNION
                SELECT target FROM dst_lex WHERE relation_label IN ('lexical sense', 'sense', 'reference')
            ),
            direct_hits AS (
                SELECT coalesce(r.subject_label, encode(r.subject, 'hex'))
                       || ' -> ' ||
                       coalesce(r.target_label, encode(r.target, 'hex')) AS chain_text,
                       r.confidence::numeric AS eff_mu,
                       r.matches::bigint AS witnesses
                FROM public.laplace_lexical_resolve($1::bytea, $3::text[], 64, 0) r
                WHERE r.target IN (SELECT id FROM dst_nodes)
            ),
            tree AS MATERIALIZED (
                SELECT t.direction, t.depth, t.parent, t.child,
                       coalesce(
                           CASE WHEN t.child_label ~ '^i[0-9]+$' THEN (
                               SELECT string_agg(DISTINCT m.lbl, ', ')
                               FROM (
                                   SELECT coalesce(public.laplace_label_text(public.blake3_send(mp.pts[1]), false), '') AS lbl
                                   FROM public.laplace_claims_each(
                                       ARRAY[public.blake3_from_bytea(t.child)], 8::bigint, ARRAY[public.laplace_bank_bit('kind','claim')], '{}'::public.blake3[], 2::smallint,
                                       ARRAY[public.laplace_text_id('synset containing lemma')]) mc,
                                        LATERAL (SELECT public.laplace_parts(mc.path) AS pts) mp
                                   WHERE cardinality(mp.pts) = 3
                               ) m
                               WHERE m.lbl <> '' AND length(m.lbl) <= 64
                           ) END,
                           t.child_label,
                           encode(t.child, 'hex')
                       ) AS label,
                       t.confidence, t.matches
                FROM public.laplace_taxonomy_tree($1::bytea, $3::text[], ARRAY[]::text[], 5, 256, 160) t
            ),
            walk AS (
                SELECT t.child AS hit_id,
                       t.depth,
                       t.parent,
                       t.label AS chain_text,
                       t.confidence AS min_conf,
                       t.matches AS min_matches
                FROM tree t
                WHERE t.direction = 'up'
                  AND t.child IN (SELECT id FROM dst_nodes)
                UNION ALL
                SELECT w.hit_id,
                       p.depth,
                       p.parent,
                       p.label || ' -> ' || w.chain_text,
                       CASE WHEN p.direction = 'self' THEN w.min_conf ELSE least(w.min_conf, p.confidence) END,
                       CASE WHEN p.direction = 'self' THEN w.min_matches ELSE least(w.min_matches, p.matches) END
                FROM walk w
                JOIN tree p ON p.child = w.parent
                           AND ((w.depth = 1 AND p.direction = 'self')
                                OR (w.depth > 1 AND p.direction = 'up' AND p.depth = w.depth - 1))
            ),
            combined AS (
                SELECT chain_text, min_conf::numeric AS eff_mu, min_matches::bigint AS witnesses
                FROM walk
                WHERE depth = 0
                UNION ALL
                SELECT chain_text, eff_mu, witnesses
                FROM direct_hits
            )
            SELECT DISTINCT ON (chain_text) chain_text, eff_mu, witnesses
            FROM combined
            ORDER BY chain_text, eff_mu DESC NULLS LAST, witnesses DESC
            LIMIT 20
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql, MapConverseReply,
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic2 });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = HypernymRelations });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = IsADstBridgeRelations });
            }, ct: ct, label: "recall_intent_is_a", onError: onError);
    }

    private static Task<IReadOnlyList<ConverseReplyRow>> RecallRelatedAsync(
        NpgsqlDataSource dataSource, byte[] topic, byte[]? topic2, string relationType,
        string? lang, byte[][]? contextIds, CancellationToken ct, NpgsqlRead.ErrorTranslator? onError)
    {
        if (lang is null && contextIds is null)
        {
            const string fastSql = """
                SELECT reply, eff_mu, witnesses
                FROM (
                    SELECT DISTINCT ON (coalesce(r.target_label, encode(r.target, 'hex')))
                           coalesce(r.target_label, encode(r.target, 'hex')) AS reply,
                           r.confidence::numeric AS eff_mu,
                           r.matches AS witnesses
                    FROM public.laplace_lexical_resolve($1::bytea, ARRAY[$3::text], 80, 0) r
                    WHERE ($2::bytea IS NULL OR r.target = $2::bytea)
                    ORDER BY coalesce(r.target_label, encode(r.target, 'hex')),
                             r.confidence DESC NULLS LAST, r.matches DESC, r.hop ASC
                ) dedup
                ORDER BY eff_mu DESC NULLS LAST, witnesses DESC NULLS LAST
                LIMIT 40
                """;
            return NpgsqlRead.ReadRowsAsync(dataSource, fastSql, MapConverseReply,
                p =>
                {
                    p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                    p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = (object?)topic2 ?? DBNull.Value });
                    p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = relationType });
                }, ct: ct, label: "recall_intent_related", onError: onError);
        }

        const string sql = """
            WITH resolved AS MATERIALIZED (
                SELECT r.hop,
                       r.target,
                       r.via_claim,
                       coalesce(r.target_label, encode(r.target, 'hex')) AS reply,
                       r.confidence::numeric AS eff_mu,
                       r.matches AS witnesses
                FROM public.laplace_lexical_resolve($1::bytea, ARRAY[$3::text], 80, 0) r
                WHERE ($2::bytea IS NULL OR r.target = $2::bytea)
            ),
            lang_codes AS MATERIALIZED (
                SELECT public.laplace_text_id($4) AS id
                WHERE $4 IS NOT NULL
                UNION
                SELECT CASE WHEN pts[1] = public.laplace_text_id($4) THEN pts[cardinality(pts)] ELSE pts[1] END
                FROM public.laplace_claims_each(
                    ARRAY[public.laplace_text_id($4)], 16::bigint, ARRAY[public.laplace_bank_bit('kind','claim')], '{}'::public.blake3[], 3::smallint,
                    ARRAY[public.laplace_text_id('Part1'), public.laplace_text_id('Part2b'), public.laplace_text_id('Part2t')]) c,
                     LATERAL (SELECT public.laplace_parts(c.path) AS pts) p
                WHERE $4 IS NOT NULL AND cardinality(pts) = 3
            ),
            ctx_coupled AS MATERIALIZED (
                SELECT c.entity, count(*)::double precision AS hits
                FROM public.laplace_couple(
                    ARRAY(SELECT public.blake3_from_bytea(x) FROM unnest(coalesce($5::bytea[], ARRAY[]::bytea[])) AS u(x)),
                    32::bigint, '{}'::public.blake3[], 0::smallint, 0.0, 64) c
                WHERE $5 IS NOT NULL AND cardinality($5) > 0
                GROUP BY c.entity
            ),
            filtered AS (
                SELECT r.reply,
                       r.eff_mu,
                       r.witnesses,
                       coalesce(cx.hits, 0.0) AS boost
                FROM resolved r
                LEFT JOIN ctx_coupled cx ON cx.entity = public.blake3_from_bytea(r.target)
                WHERE $4 IS NULL
                   OR r.hop = 1
                   OR (
                       r.via_claim IS NOT NULL
                       AND EXISTS (
                           SELECT 1
                           FROM public.laplace_physicalities(ARRAY[public.blake3_from_bytea(r.via_claim)]) vc
                           CROSS JOIN LATERAL (SELECT public.laplace_parts(vc.path) AS vpts) vp
                           CROSS JOIN LATERAL unnest(ARRAY[vp.vpts[1], vp.vpts[cardinality(vp.vpts)]]) AS cand(sid)
                           JOIN public.laplace_physicalities(ARRAY[cand.sid]) sp ON sp.entity = cand.sid
                           CROSS JOIN LATERAL (SELECT public.laplace_parts(sp.path) AS spts) spp
                           WHERE cardinality(spp.spts) >= 2
                             AND spp.spts[2] = ANY(ARRAY(SELECT id FROM lang_codes))
                       )
                   )
            )
            SELECT DISTINCT ON (reply) reply, eff_mu, witnesses
            FROM filtered
            ORDER BY reply, boost DESC, eff_mu DESC NULLS LAST, witnesses DESC
            LIMIT 40
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql, MapConverseReply,
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = (object?)topic2 ?? DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = relationType });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)lang ?? DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = (object?)contextIds ?? DBNull.Value });
            }, ct: ct, label: "recall_intent_related", onError: onError);
    }

    private static Task<IReadOnlyList<ConverseReplyRow>> RecallReasonAsync(
        NpgsqlDataSource dataSource, byte[] topic, byte[] topic2, string? relationType,
        CancellationToken ct, NpgsqlRead.ErrorTranslator? onError)
    {
        string[] bridgeRels = string.IsNullOrWhiteSpace(relationType)
            ? DefaultReasonBridgeRelations
            : [relationType];
        string[] resolveRels = string.IsNullOrWhiteSpace(relationType)
            ? IsADstBridgeRelations
            : [.. IsADstBridgeRelations.Append(relationType).Distinct(StringComparer.Ordinal)];

        const string sql = """
            WITH src_lex AS MATERIALIZED (
                SELECT r.subject, r.subject_label, r.relation_label, r.target, r.target_label,
                       r.confidence, r.matches
                FROM public.laplace_lexical_resolve($1::bytea, $5::text[], 48, 0) r
            ),
            dst_lex AS MATERIALIZED (
                SELECT r.subject, r.relation_label, r.target
                FROM public.laplace_lexical_resolve($2::bytea, $5::text[], 48, 0) r
            ),
            src_synsets AS MATERIALIZED (
                SELECT public.blake3_from_bytea($1) AS id
                UNION
                (
                    SELECT public.blake3_from_bytea(subject) FROM src_lex
                    UNION
                    SELECT public.blake3_from_bytea(target) FROM src_lex WHERE relation_label IN ('lexical sense', 'sense', 'reference')
                    LIMIT 15
                )
            ),
            dst_synsets AS MATERIALIZED (
                SELECT public.blake3_from_bytea($2) AS id
                UNION
                (
                    SELECT public.blake3_from_bytea(subject) FROM dst_lex
                    UNION
                    SELECT public.blake3_from_bytea(target) FROM dst_lex WHERE relation_label IN ('lexical sense', 'sense', 'reference')
                    LIMIT 15
                )
            ),
            direct_lex AS (
                SELECT coalesce(s.subject_label, encode(s.subject, 'hex'))
                       || ' -> ' ||
                       coalesce(s.target_label, encode(s.target, 'hex')) AS chain_text,
                       s.confidence::numeric AS eff_mu,
                       s.matches::bigint AS witnesses,
                       (1.0 - coalesce(s.confidence, 0.5))::double precision AS cost
                FROM src_lex s
                WHERE public.blake3_from_bytea(s.target) IN (SELECT id FROM dst_synsets)
                  AND ($3 IS NULL OR $3 = '' OR s.relation_label = $3)
            ),
            bridge_ids AS MATERIALIZED (
                SELECT ARRAY(SELECT public.laplace_text_id(r) FROM unnest($4::text[]) AS r) AS rels,
                       CASE WHEN $3 IS NULL OR $3 = '' THEN NULL ELSE ARRAY[public.laplace_text_id($3)] END AS direct_rels
            ),
            pull_fwd AS MATERIALIZED (
                SELECT p.id, p.chain, p.rating, p.deviation, p.claim, p.cost, p.goal
                FROM bridge_ids br
                CROSS JOIN LATERAL public.laplace_pull(
                    ARRAY(SELECT id FROM src_synsets),
                    ARRAY(SELECT id FROM dst_synsets),
                    5, 32::bigint, 512::bigint, br.rels) p
                WHERE p.claim IS NOT NULL
            ),
            pull_bwd AS MATERIALIZED (
                SELECT p.id, p.chain, p.rating, p.deviation, p.claim, p.cost
                FROM bridge_ids br
                CROSS JOIN LATERAL public.laplace_pull(
                    ARRAY(SELECT id FROM dst_synsets),
                    ARRAY(SELECT id FROM src_synsets),
                    5, 32::bigint, 512::bigint, br.rels) p
                WHERE p.claim IS NOT NULL
            ),
            pulled AS MATERIALIZED (
                SELECT p.chain, p.rating, p.deviation, p.claim, p.cost
                FROM bridge_ids br
                CROSS JOIN LATERAL public.laplace_pull(
                    ARRAY(SELECT id FROM src_synsets),
                    ARRAY(SELECT id FROM dst_synsets),
                    4, 64::bigint, 512::bigint, br.direct_rels) p
                WHERE p.goal AND p.claim IS NOT NULL
                UNION ALL
                SELECT (
                           p1.chain || ARRAY(
                               SELECT p2.chain[i]
                               FROM generate_subscripts(p2.chain, 1) AS g(i)
                               WHERE i < cardinality(p2.chain)
                               ORDER BY i DESC
                           )
                       ) AS chain,
                       CASE WHEN coalesce(p1.rating, 1500.0) <= coalesce(p2.rating, 1500.0) THEN p1.rating ELSE p2.rating END AS rating,
                       CASE WHEN coalesce(p1.rating, 1500.0) <= coalesce(p2.rating, 1500.0) THEN p1.deviation ELSE p2.deviation END AS deviation,
                       p1.claim,
                       p1.cost + p2.cost AS cost
                FROM pull_fwd p1
                JOIN pull_bwd p2 ON p1.id = p2.id
            ),
            standings AS MATERIALIZED (
                SELECT s.claim, s.matches
                FROM public.laplace_standings(ARRAY(SELECT DISTINCT claim FROM pulled WHERE claim IS NOT NULL)) s
            ),
            rendered AS (
                SELECT chain_text, eff_mu, witnesses, cost FROM direct_lex
                UNION ALL
                SELECT array_to_string(ARRAY(
                           SELECT coalesce(public.laplace_label_text(public.blake3_send(x), false), encode(public.blake3_send(x), 'hex'))
                           FROM unnest(coalesce(p.chain, ARRAY[]::public.blake3[])) AS x
                       ), ' -> ') AS chain_text,
                       public.laplace_confidence(p.rating, p.deviation, 2)::numeric AS eff_mu,
                       coalesce(st.matches, 1)::bigint AS witnesses,
                       p.cost
                FROM pulled p
                LEFT JOIN standings st ON st.claim = p.claim
            ),
            dedup AS (
                SELECT DISTINCT ON (chain_text) chain_text, eff_mu, witnesses, cost
                FROM rendered
                WHERE chain_text IS NOT NULL AND chain_text <> ''
                ORDER BY chain_text, cost ASC
            )
            SELECT chain_text, eff_mu, witnesses
            FROM dedup
            ORDER BY cost ASC
            LIMIT 20
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql, MapConverseReply,
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic2 });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)relationType ?? DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = bridgeRels });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = resolveRels });
            }, ct: ct, label: "recall_intent_reason", onError: onError);
    }

    private static Task<IReadOnlyList<ConverseReplyRow>> RecallWalkAsync(
        NpgsqlDataSource dataSource, byte[] topic, string? relationType, byte[][]? contextIds,
        CancellationToken ct, NpgsqlRead.ErrorTranslator? onError)
    {
        const string sql = """
            WITH mid AS MATERIALIZED (
                SELECT CASE WHEN $2 IS NULL OR $2 = '' THEN NULL ELSE ARRAY[public.laplace_text_id($2)] END AS rels
            ),
            ctx_coupled AS MATERIALIZED (
                SELECT c.entity, count(*)::double precision AS hits
                FROM public.laplace_couple(
                    ARRAY(SELECT public.blake3_from_bytea(x) FROM unnest(coalesce($3::bytea[], ARRAY[]::bytea[])) AS u(x)),
                    32::bigint, '{}'::public.blake3[], 0::smallint, 0.0, 64) c
                WHERE $3 IS NOT NULL AND cardinality($3) > 0
                GROUP BY c.entity
            ),
            pulled AS MATERIALIZED (
                SELECT p.id, p.chain, p.rating, p.deviation, p.claim, p.hops, p.cost
                FROM mid m,
                     public.laplace_pull(
                         ARRAY[public.blake3_from_bytea($1)],
                         NULL,
                         3, 32::bigint, 256::bigint, m.rels) p
                WHERE p.claim IS NOT NULL
            ),
            standings AS MATERIALIZED (
                SELECT s.claim, s.matches
                FROM public.laplace_standings(ARRAY(SELECT DISTINCT claim FROM pulled WHERE claim IS NOT NULL)) s
            )
            SELECT array_to_string(ARRAY(
                       SELECT coalesce(public.laplace_label_text(public.blake3_send(x), false), encode(public.blake3_send(x), 'hex'))
                       FROM unnest(coalesce(p.chain, ARRAY[]::public.blake3[])) AS x
                   ), ' -> '),
                   public.laplace_confidence(p.rating, p.deviation, 2)::numeric,
                   coalesce(st.matches, 1)::bigint
            FROM pulled p
            LEFT JOIN standings st ON st.claim = p.claim
            LEFT JOIN ctx_coupled cx ON cx.entity = p.id
            ORDER BY coalesce(cx.hits, 0.0) DESC, p.hops ASC, p.cost ASC
            LIMIT 40
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql, MapConverseReply,
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)relationType ?? DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = (object?)contextIds ?? DBNull.Value });
            }, ct: ct, label: "recall_intent_walk", onError: onError);
    }

    private static Task<IReadOnlyList<ConverseReplyRow>> RecallCompleteAsync(
        NpgsqlDataSource dataSource, byte[] topic, byte[][]? contextIds,
        CancellationToken ct, NpgsqlRead.ErrorTranslator? onError)
    {
        const string sql = """
            WITH phys AS MATERIALIZED (
                SELECT public.laplace_parts(ph.path) AS pts
                FROM public.laplace_physicalities(ARRAY[public.blake3_from_bytea($1)]) ph
                LIMIT 1
            ),
            seq AS MATERIALIZED (
                SELECT ARRAY(
                    SELECT public.blake3_from_bytea(x)
                    FROM unnest(coalesce($2::bytea[], ARRAY[]::bytea[])) AS u(x)
                    WHERE x IS NOT NULL
                ) || coalesce(
                    (SELECT CASE WHEN cardinality(pts) > 0 THEN pts ELSE ARRAY[public.blake3_from_bytea($1)] END FROM phys),
                    ARRAY[public.blake3_from_bytea($1)]
                ) AS ids
            )
            SELECT coalesce(public.laplace_label_text(public.blake3_send(f.next), false), encode(public.blake3_send(f.next), 'hex')),
                   f.times::numeric,
                   f.paths
            FROM seq,
                 public.laplace_forward_suffix(seq.ids, 32::bigint) f
            ORDER BY f.paths DESC NULLS LAST, f.times DESC NULLS LAST
            LIMIT 40
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql, MapConverseReply,
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bytea, Value = (object?)contextIds ?? DBNull.Value });
            }, ct: ct, label: "recall_intent_complete", onError: onError);
    }

    public readonly record struct CompletionRow(
        string ObjectIdHex, string TypeIdHex, decimal EffectiveMu, long Witnesses, string ObjectLabel);

    public static Task<IReadOnlyList<CompletionRow>> CompletionsAsync(
        NpgsqlConnection conn, string prompt, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            WITH tid AS (
                SELECT public.laplace_text_id($1) AS id
            ),
            phys AS (
                SELECT ph.path
                FROM tid t
                LEFT JOIN LATERAL public.laplace_physicalities(ARRAY[t.id]) ph ON t.id IS NOT NULL
            ),
            parts AS (
                SELECT coalesce(
                    public.laplace_parts(p.path),
                    CASE WHEN t.id IS NOT NULL THEN ARRAY[t.id] ELSE ARRAY[]::public.blake3[] END
                ) AS ids
                FROM tid t
                LEFT JOIN phys p ON true
            )
            SELECT encode(public.blake3_send(f.next), 'hex'),
                   repeat('0', 32),
                   coalesce(f.times, 0)::numeric,
                   coalesce(f.paths, 0)::bigint,
                   coalesce(public.laplace_label_text(public.blake3_send(f.next), false), encode(public.blake3_send(f.next), 'hex'))
            FROM parts, public.laplace_forward(parts.ids, 32::bigint) f
            ORDER BY f.paths DESC NULLS LAST, f.times DESC NULLS LAST
            LIMIT greatest(0, $2)
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new CompletionRow(r.GetString(0), r.GetString(1), r.GetDecimal(2), r.GetInt64(3), r.GetString(4)),
            p =>
            {
                p.AddWithValue(prompt);
                p.AddWithValue(limit);
            }, ct: ct, label: "completions", onError: onError);
    }

    public readonly record struct WalkBranchStepRow(
        int Depth, string[] PathHex, string[] TypePathHex, string EntityIdHex, string EntityLabel,
        decimal EffMu, decimal PathMu, long Witnesses);

    public static Task<IReadOnlyList<WalkBranchStepRow>> ExplainTraceStepsAsync(
        NpgsqlConnection conn, string prompt, int depth, int beam, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            WITH seed AS (
                SELECT public.blake3_from_bytea(public.laplace_resolve_ref($1)) AS id
            ),
            pulled AS MATERIALIZED (
                SELECT p.hops, p.chain, p.claims, p.id, p.rating, p.deviation, p.cost
                FROM seed s,
                     public.laplace_pull(ARRAY[s.id], NULL, greatest(1, $2), greatest(1, $3)::bigint, 512::bigint) p
                WHERE s.id IS NOT NULL
                  AND p.claims IS NOT NULL
                  AND cardinality(p.claims) > 0
                  AND p.claims[cardinality(p.claims)] IS NOT NULL
            ),
            standings AS MATERIALIZED (
                SELECT s.claim, s.matches
                FROM public.laplace_standings(ARRAY(SELECT DISTINCT claims[cardinality(claims)] FROM pulled)) s
            )
            SELECT p.hops,
                   ARRAY(SELECT encode(public.blake3_send(x), 'hex') FROM unnest(coalesce(p.chain, ARRAY[]::public.blake3[])) AS x),
                   ARRAY(SELECT encode(public.blake3_send(x), 'hex') FROM unnest(coalesce(p.claims, ARRAY[]::public.blake3[])) AS x),
                   encode(public.blake3_send(p.id), 'hex'),
                   coalesce(public.laplace_label_text(public.blake3_send(p.id), false), encode(public.blake3_send(p.id), 'hex')),
                   public.laplace_confidence(p.rating, p.deviation, 2)::numeric,
                   p.cost::numeric,
                   coalesce(st.matches, 1)::bigint
            FROM pulled p
            LEFT JOIN standings st ON st.claim = p.claims[cardinality(p.claims)]
            ORDER BY p.hops, p.cost
            LIMIT greatest(1, $3) * 8
            """;
        return NpgsqlRead.ReadRowsAsync(conn, sql,
            static r => new WalkBranchStepRow(
                r.GetInt32(0), r.GetFieldValue<string[]>(1), r.GetFieldValue<string[]>(2),
                r.GetString(3), r.GetString(4), r.GetDecimal(5), r.GetDecimal(6), r.GetInt64(7)),
            p =>
            {
                p.AddWithValue(prompt);
                p.AddWithValue(depth);
                p.AddWithValue(beam);
            }, ct: ct, label: "explain_trace_steps", onError: onError);
    }

    public readonly record struct WalkBranchRow(
        int Depth, string Path, decimal EffMu, decimal PathMu, long Witnesses);

    public static Task<IReadOnlyList<WalkBranchRow>> WalkBranchesAsync(
        NpgsqlDataSource dataSource, string? prompt, string? entityHex, string? relationType,
        int depth, int breadth, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            WITH seed AS (
                SELECT CASE
                    WHEN $2 IS NOT NULL AND length($2) = 32 THEN public.blake3_from_bytea(decode($2, 'hex'))
                    WHEN $1 IS NOT NULL THEN public.blake3_from_bytea(public.laplace_resolve_ref($1))
                    ELSE NULL
                END AS id
            ),
            mid AS (
                SELECT CASE WHEN $3 IS NULL OR $3 = '' THEN NULL ELSE ARRAY[public.laplace_text_id($3)] END AS rels
            ),
            pulled AS MATERIALIZED (
                SELECT p.hops, p.chain, p.rating, p.deviation, p.cost, p.claim
                FROM seed s, mid m,
                     public.laplace_pull(ARRAY[s.id], NULL, greatest(1, $4), greatest(1, $5)::bigint, 512::bigint, m.rels) p
                WHERE s.id IS NOT NULL AND p.claim IS NOT NULL
            ),
            standings AS MATERIALIZED (
                SELECT s.claim, s.matches
                FROM public.laplace_standings(ARRAY(SELECT DISTINCT claim FROM pulled WHERE claim IS NOT NULL)) s
            )
            SELECT p.hops,
                   array_to_string(ARRAY(
                       SELECT coalesce(public.laplace_label_text(public.blake3_send(x), false), encode(public.blake3_send(x), 'hex'))
                       FROM unnest(coalesce(p.chain, ARRAY[]::public.blake3[])) AS x
                   ), ' -> '),
                   public.laplace_confidence(p.rating, p.deviation, 2)::numeric,
                   p.cost::numeric,
                   coalesce(st.matches, 1)::bigint
            FROM pulled p
            LEFT JOIN standings st ON st.claim = p.claim
            ORDER BY p.hops, p.cost
            LIMIT 100
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new WalkBranchRow(r.GetInt32(0), r.GetString(1), r.GetDecimal(2), r.GetDecimal(3), r.GetInt64(4)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)prompt ?? DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)entityHex ?? DBNull.Value });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)relationType ?? DBNull.Value });
                p.AddWithValue(depth);
                p.AddWithValue(breadth);
            }, ct: ct, label: "walk_branches", onError: onError);
    }

    public readonly record struct QueryShapeRow(
        string Shape, string Summary, bool NeedsTopic2, bool NeedsType, bool AcceptsLang);

    public static Task<IReadOnlyList<QueryShapeRow>> QueryShapesAsync(
        NpgsqlDataSource dataSource, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        IReadOnlyList<QueryShapeRow> rows =
        [
            new("define", "Definitional assertions for a topic", false, false, true),
            new("describe", "Definitions and highest-standing assertions for a topic", false, false, true),
            new("what_is", "Taxonomic supertype (hypernym) assertions", false, false, true),
            new("related", "Rated assertions filtered by relation type", false, true, true),
            new("is_a", "Test taxonomic hypernym chain between two topics", true, false, false),
            new("reason", "Shortest rated chain between two topics", true, false, false),
            new("walk", "Best-first rated beam walk from a topic", false, false, false),
            new("complete", "Forward trajectory suffix continuation", false, false, false),
        ];
        return Task.FromResult(rows);
    }

    public readonly record struct RelationBandRow(
        int Band, string Name, double Rank, long RelationTypes, long ConsensusRows);

    public static Task<IReadOnlyList<RelationBandRow>> RelationBandsAsync(
        NpgsqlDataSource dataSource, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        var bandNums = new List<int>();
        var bandNames = new List<string>();
        var bandRanks = new List<double>();
        var predicates = new List<string>();
        var predCounts = new List<long>();

        foreach (var def in GovernedBands)
        {
            foreach (var pred in def.Predicates)
            {
                bandNums.Add(def.Band);
                bandNames.Add(def.Name);
                bandRanks.Add(def.Rank);
                predicates.Add(pred);
                predCounts.Add(def.Predicates.Length);
            }
        }

        const string sql = """
            WITH catalog AS (
                SELECT band, name, rank, pred_cnt, public.laplace_text_id(pred) AS pid
                FROM unnest($1::int4[], $2::text[], $3::float8[], $4::text[], $5::int8[])
                     AS t(band, name, rank, pred, pred_cnt)
            ),
            counts AS (
                SELECT c.band, c.name, c.rank, max(c.pred_cnt) AS relation_types,
                       coalesce(sum(hc.claims + hc.observations), 0)::bigint AS consensus_rows
                FROM catalog c
                LEFT JOIN LATERAL public.laplace_holder_counts(ARRAY[c.pid], -1::smallint, 3::smallint) hc ON true
                GROUP BY c.band, c.name, c.rank
            )
            SELECT band, name, rank, relation_types, consensus_rows
            FROM counts
            ORDER BY band ASC
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql,
            static r => new RelationBandRow(r.GetInt32(0), r.GetString(1), r.GetDouble(2), r.GetInt64(3), r.GetInt64(4)),
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Integer, Value = bandNums.ToArray() });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = bandNames.ToArray() });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Double, Value = bandRanks.ToArray() });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = predicates.ToArray() });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bigint, Value = predCounts.ToArray() });
            },
            ct: ct, label: "relation_bands", onError: onError);
    }

    public static Task<IReadOnlyList<ConverseReplyRow>> BandFactsAsync(
        NpgsqlDataSource dataSource, byte[] topic, int[]? bands, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        var predicates = ResolveBandPredicates(bands);
        const string sql = """
            WITH mid AS MATERIALIZED (
                SELECT CASE
                    WHEN $2 IS NULL OR cardinality($2) = 0 THEN NULL
                    ELSE ARRAY(SELECT public.laplace_text_id(p) FROM unnest($2::text[]) AS p)
                END AS rels
            ),
            senses AS MATERIALIZED (
                SELECT p.pts[cardinality(p.pts)] AS sense_id
                FROM public.laplace_claims_each(
                    ARRAY[public.blake3_from_bytea($1)], 16::bigint, ARRAY[public.laplace_bank_bit('kind','claim')], '{}'::public.blake3[], 1::smallint,
                    ARRAY[public.laplace_text_id('lexical sense')]) c,
                     LATERAL (SELECT public.laplace_parts(c.path) AS pts) p
                WHERE cardinality(p.pts) = 3
            ),
            seeds AS MATERIALIZED (
                SELECT public.blake3_from_bytea($1) AS id
                UNION
                SELECT sp.spts[cardinality(sp.spts)]
                FROM senses s
                JOIN public.laplace_physicalities(ARRAY(SELECT sense_id FROM senses)) ph ON ph.entity = s.sense_id
                CROSS JOIN LATERAL (SELECT public.laplace_parts(ph.path) AS spts) sp
                WHERE cardinality(sp.spts) >= 3
                UNION
                SELECT pr.pts[cardinality(pr.pts)]
                FROM senses s,
                     public.laplace_claims_each(
                         ARRAY[s.sense_id], 4::bigint, ARRAY[public.laplace_bank_bit('kind','claim')], '{}'::public.blake3[], 1::smallint,
                         ARRAY[public.laplace_text_id('reference')]) c,
                     LATERAL (SELECT public.laplace_parts(c.path) AS pts) pr
                WHERE cardinality(pr.pts) = 3
                LIMIT 10
            ),
            claims AS (
                SELECT public.laplace_parts(c.path) AS pts,
                       public.laplace_confidence(c.rating, c.deviation, 2::double precision)::numeric AS eff_mu,
                       c.matches AS witnesses
                FROM mid m,
                     public.laplace_claims_each(
                         ARRAY(SELECT id FROM seeds),
                         greatest(8, $3 * 2)::bigint,
                         ARRAY[public.laplace_bank_bit('kind','claim')],
                         '{}'::public.blake3[],
                         3::smallint,
                         m.rels) c
            ),
            formatted AS (
                SELECT CASE
                           WHEN pts[1] = ANY(ARRAY(SELECT id FROM seeds)) AND cardinality(pts) >= 3 THEN
                               coalesce(public.laplace_label_text(public.blake3_send(pts[2]), false), encode(public.blake3_send(pts[2]), 'hex'))
                               || ': ' ||
                               coalesce(public.laplace_label_text(public.blake3_send(pts[cardinality(pts)]), false), encode(public.blake3_send(pts[cardinality(pts)]), 'hex'))
                           WHEN cardinality(pts) >= 3 THEN
                               coalesce(public.laplace_label_text(public.blake3_send(pts[1]), false), encode(public.blake3_send(pts[1]), 'hex'))
                               || ' [' || coalesce(public.laplace_label_text(public.blake3_send(pts[2]), false), encode(public.blake3_send(pts[2]), 'hex')) || ']'
                           ELSE
                               coalesce(public.laplace_label_text(public.blake3_send(pts[cardinality(pts)]), false), encode(public.blake3_send(pts[cardinality(pts)]), 'hex'))
                       END AS reply,
                       eff_mu,
                       witnesses
                FROM claims
                WHERE cardinality(pts) >= 2
            )
            SELECT DISTINCT ON (reply) reply, eff_mu, witnesses
            FROM formatted
            ORDER BY reply, eff_mu DESC NULLS LAST, witnesses DESC
            LIMIT greatest(0, $3)
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql, MapConverseReply,
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = (object?)predicates ?? DBNull.Value });
                p.AddWithValue(limit);
            }, ct: ct, label: "band_facts", onError: onError);
    }

    public static Task<IReadOnlyList<ConverseReplyRow>> WalkStrongestAsync(
        NpgsqlDataSource dataSource, byte[] topic, int depth, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null) =>
        WalkBranchesBeamAsync(dataSource, topic, null, null, depth, 8, 20, ct, onError);

    public static Task<IReadOnlyList<ConverseReplyRow>> WalkBranchesBeamAsync(
        NpgsqlDataSource dataSource, byte[] topic, string? relationType, int[]? bands,
        int depth, int breadth, int limit, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        var bandPredicates = ResolveBandPredicates(bands);
        List<string> relFilter = [];
        if (!string.IsNullOrWhiteSpace(relationType))
            relFilter.Add(relationType.Trim());
        if (bandPredicates is not null)
            relFilter.AddRange(bandPredicates);
        string[]? middleNames = relFilter.Count == 0 ? null : [.. relFilter.Distinct(StringComparer.Ordinal)];

        const string sql = """
            WITH mid AS (
                SELECT CASE
                    WHEN $2 IS NULL OR cardinality($2) = 0 THEN NULL
                    ELSE ARRAY(SELECT public.laplace_text_id(p) FROM unnest($2::text[]) AS p)
                END AS rels
            ),
            pulled AS MATERIALIZED (
                SELECT p.chain, p.rating, p.deviation, p.claim
                FROM mid m,
                     public.laplace_pull(ARRAY[public.blake3_from_bytea($1)], NULL, greatest(1, $3), greatest(1, $4)::bigint, 512::bigint, m.rels) p
                WHERE p.claim IS NOT NULL
            ),
            standings AS MATERIALIZED (
                SELECT s.claim, s.matches
                FROM public.laplace_standings(ARRAY(SELECT DISTINCT claim FROM pulled WHERE claim IS NOT NULL)) s
            )
            SELECT array_to_string(ARRAY(
                       SELECT coalesce(public.laplace_label_text(public.blake3_send(x), false), encode(public.blake3_send(x), 'hex'))
                       FROM unnest(coalesce(p.chain, ARRAY[]::public.blake3[])) AS x
                   ), ' -> '),
                   public.laplace_confidence(p.rating, p.deviation, 2)::numeric,
                   coalesce(s.matches, 1)::bigint
            FROM pulled p
            LEFT JOIN standings s ON s.claim = p.claim
            ORDER BY public.laplace_confidence(p.rating, p.deviation, 2::double precision) DESC NULLS LAST
            LIMIT greatest(0, $5)
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql, MapConverseReply,
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = (object?)middleNames ?? DBNull.Value });
                p.AddWithValue(depth);
                p.AddWithValue(breadth);
                p.AddWithValue(limit);
            }, ct: ct, label: "walk_branches_beam", onError: onError);
    }

    public static Task<IReadOnlyList<ConverseReplyRow>> AstarPathAsync(
        NpgsqlDataSource dataSource, byte[] topic, byte[] topic2, int depth,
        bool directed, bool useGeometry, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            WITH pulled AS MATERIALIZED (
                SELECT p.id, p.chain, p.claims, p.rating, p.deviation, p.claim, p.cost
                FROM public.laplace_pull(
                    ARRAY[public.blake3_from_bytea($1)],
                    ARRAY[public.blake3_from_bytea($2)],
                    greatest(1, $3), 64::bigint, 1024::bigint) p
                WHERE p.goal AND p.claim IS NOT NULL
            ),
            checked AS MATERIALIZED (
                SELECT p.id, p.chain, p.rating, p.deviation, p.claim, p.cost
                FROM pulled p
                WHERE NOT $4
                   OR (
                       cardinality(p.claims) > 0
                       AND NOT EXISTS (
                           SELECT 1
                           FROM unnest(p.claims) WITH ORDINALITY AS cl(cid, ord)
                           JOIN public.laplace_physicalities(ARRAY[cl.cid]) ph ON ph.entity = cl.cid
                           WHERE (public.laplace_parts(ph.path))[1] <> p.chain[cl.ord]
                       )
                   )
            ),
            goal_coord AS MATERIALIZED (
                SELECT c.x, c.y, c.z, c.m
                FROM public.laplace_entity_coords(ARRAY[public.blake3_from_bytea($2)]) c
                WHERE $5
                LIMIT 1
            ),
            chain_coords AS MATERIALIZED (
                SELECT c.id, c.x, c.y, c.z, c.m
                FROM public.laplace_entity_coords(ARRAY(
                    SELECT DISTINCT x
                    FROM checked ch, unnest(coalesce(ch.chain, ARRAY[]::public.blake3[])) AS x
                )) c
                WHERE $5
            ),
            standings AS MATERIALIZED (
                SELECT s.claim, s.matches
                FROM public.laplace_standings(ARRAY(SELECT DISTINCT claim FROM checked WHERE claim IS NOT NULL)) s
            )
            SELECT array_to_string(ARRAY(
                       SELECT coalesce(public.laplace_label_text(public.blake3_send(x), false), encode(public.blake3_send(x), 'hex'))
                       FROM unnest(coalesce(ch.chain, ARRAY[]::public.blake3[])) AS x
                   ), ' -> '),
                   public.laplace_confidence(ch.rating, ch.deviation, 2)::numeric,
                   coalesce(s.matches, 1)::bigint
            FROM checked ch
            LEFT JOIN standings s ON s.claim = ch.claim
            LEFT JOIN goal_coord gc ON true
            LEFT JOIN LATERAL (
                SELECT avg(sqrt(
                    power(cc.x - gc.x, 2) + power(cc.y - gc.y, 2) +
                    power(cc.z - gc.z, 2) + power(cc.m - gc.m, 2))) AS mean_dist
                FROM unnest(coalesce(ch.chain, ARRAY[]::public.blake3[])) AS hop
                JOIN chain_coords cc ON cc.id = hop
                WHERE $5 AND gc.x IS NOT NULL AND hop <> public.blake3_from_bytea($2)
            ) geom ON true
            ORDER BY CASE
                WHEN $5 AND geom.mean_dist IS NOT NULL THEN
                    ch.cost + 0.1 * geom.mean_dist
                ELSE ch.cost
            END ASC
            LIMIT 20
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql, MapConverseReply,
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic2 });
                p.AddWithValue(depth);
                p.AddWithValue(directed);
                p.AddWithValue(useGeometry);
            }, ct: ct, label: "astar_path", onError: onError);
    }

    public static Task<IReadOnlyList<ConverseReplyRow>> WalkContinuationsAsync(
        NpgsqlDataSource dataSource, byte[] topic, int steps, int maxStride,
        double spread, int breadth, long? seed, CancellationToken ct,
        NpgsqlRead.ErrorTranslator? onError = null)
    {
        const string sql = """
            WITH phys AS MATERIALIZED (
                SELECT public.laplace_parts(ph.path) AS pts
                FROM public.laplace_physicalities(ARRAY[public.blake3_from_bytea($1)]) ph
                LIMIT 1
            ),
            parts AS MATERIALIZED (
                SELECT coalesce(
                    (SELECT CASE
                        WHEN cardinality(pts) = 0 THEN ARRAY[public.blake3_from_bytea($1)]
                        WHEN $3 > 0 AND cardinality(pts) > $3 THEN pts[(cardinality(pts) - $3 + 1):cardinality(pts)]
                        ELSE pts
                    END FROM phys),
                    ARRAY[public.blake3_from_bytea($1)]
                ) AS ids
            ),
            fwd AS MATERIALIZED (
                SELECT f.next, f.times, f.paths
                FROM parts p,
                     public.laplace_forward_suffix(p.ids, greatest(1, $5)::bigint) f
            ),
            mx AS MATERIALIZED (
                SELECT max(times) AS max_t FROM fwd
            )
            SELECT coalesce(public.laplace_label_text(public.blake3_send(f.next), false), encode(public.blake3_send(f.next), 'hex')),
                   f.times::numeric,
                   f.paths
            FROM fwd f, mx
            WHERE mx.max_t IS NULL OR f.times >= mx.max_t * (1.0 - least(1.0, greatest(0.0, $4)))
            ORDER BY f.paths DESC NULLS LAST,
                     f.times DESC NULLS LAST,
                     CASE WHEN $6 IS NULL THEN 0 ELSE hashtextextended(encode(public.blake3_send(f.next), 'hex'), $6) END
            LIMIT greatest(1, $2)
            """;
        return NpgsqlRead.ReadRowsAsync(dataSource, sql, MapConverseReply,
            p =>
            {
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = topic });
                p.AddWithValue(Math.Max(1, steps));
                p.AddWithValue(maxStride);
                p.AddWithValue(spread);
                p.AddWithValue(Math.Max(1, breadth));
                p.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = (object?)seed ?? DBNull.Value });
            }, ct: ct, label: "walk_continuations", onError: onError);
    }
}
