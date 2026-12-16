-- Desktop integration check. Receive only the tested witness and a set of
-- account IDs. No draft text, branch structure or intermediate IDs are supplied.
-- Follow positive, explicitly sourced "Shows" occurrences from this edition.
WITH RECURSIVE
 testimony AS MATERIALIZED (
   SELECT DISTINCT claim
   FROM laplace_testimony(:'claims'::blake3[], ARRAY[:'witness'::blake3])
   WHERE source=:'witness'::blake3 AND score=1
 ),
 account AS MATERIALIZED (
   SELECT t.claim, laplace_parts(a.path) AS parts
   FROM testimony t JOIN physicality a ON a.entity=t.claim
   WHERE (laplace_parts(a.path))[2] IN (laplace_text_id('Shows'),laplace_text_id('Denies'))
 ),
 occurrence AS MATERIALIZED (
   SELECT a.claim, a.parts[2] AS mode, laplace_parts(r.path) AS relation, unnest(laplace_parts(e.path)) AS item
   FROM account a
   JOIN physicality r ON r.entity=a.parts[3]
   JOIN physicality e ON e.entity=a.parts[1]
 ),
 citation AS MATERIALIZED (
   SELECT o.claim, o.mode, o.relation, (laplace_parts(c.path))[2] AS document
   FROM occurrence o JOIN physicality c ON c.entity=o.item
   WHERE (laplace_parts(c.path))[1]=laplace_text_id('citation')
     AND (laplace_parts(c.path))[3] IN (laplace_text_id('Record'),laplace_text_id('Observation'))
 ),
 evidence AS MATERIALIZED (
   SELECT DISTINCT c.claim, c.mode, c.relation[1] AS subject, c.relation[2] AS predicate,
          c.relation[3] AS object, (laplace_parts(u.path))[2] AS url
   FROM citation c
   JOIN physicality d ON d.entity=c.document AND (laplace_parts(d.path))[1]=laplace_text_id('document')
   JOIN physicality u ON u.entity=(laplace_parts(d.path))[3] AND (laplace_parts(u.path))[1]=laplace_text_id('URL')
 ),
 trail(endpoint,visited,links) AS (
    SELECT laplace_text_id(convert_from(decode(:'start_hex','hex'),'UTF8')),ARRAY[laplace_text_id(convert_from(decode(:'start_hex','hex'),'UTF8'))], '[]'::jsonb
    UNION ALL
    SELECT e.object, array_append(t.visited,e.object),
           t.links || jsonb_build_object('from',laplace_text(e.subject),'via',laplace_text(e.predicate),
                                  'to',laplace_text(e.object),'url',laplace_text(e.url),'claim',e.claim::text)
    FROM trail t JOIN evidence e ON e.subject=t.endpoint
    WHERE e.mode=laplace_text_id('Shows') AND NOT e.object=ANY(t.visited) AND t.endpoint<>laplace_text_id(convert_from(decode(:'finish_hex','hex'),'UTF8'))
 )
 SELECT jsonb_build_object('accounts',(SELECT count(*) FROM testimony),'denials',
   (SELECT coalesce(jsonb_agg(laplace_text(subject) ORDER BY subject),'[]'::jsonb)
    FROM evidence WHERE mode=laplace_text_id('Denies') AND object=laplace_text_id(convert_from(decode(:'finish_hex','hex'),'UTF8'))),
   'path', (SELECT links FROM trail WHERE endpoint=laplace_text_id(convert_from(decode(:'finish_hex','hex'),'UTF8')) ORDER BY cardinality(visited),links LIMIT 1));
