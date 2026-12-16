-- Integration check. Start with precisely the scoped witness and edition root.
-- Walk the nested occurrence paths independently of the restored editor fields.
-- Preserve repeated occurrences in different scenes or cuts even when IDs match.
WITH
 registered AS MATERIALIZED (
   SELECT claim FROM laplace_testimony(ARRAY[:'root'::blake3],ARRAY[:'witness'::blake3])
   WHERE source=:'witness'::blake3 AND claim=:'root'::blake3 AND score=1
 ),
 cuts AS MATERIALIZED (
   SELECT item.n AS cut_no,laplace_text((laplace_parts(c.path))[2]) AS cut, (laplace_parts(c.path))[3] AS timeline
   FROM registered r JOIN physicality e ON e.entity=r.claim
   JOIN physicality k ON k.entity=(laplace_parts(e.path))[3]
   CROSS JOIN LATERAL unnest((laplace_parts(k.path))[2:]) WITH ORDINALITY AS item(id,n)
   JOIN physicality c ON c.entity=item.id
   WHERE (laplace_parts(e.path))[2]=laplace_text_id('contains')
     AND (laplace_parts(k.path))[1]=laplace_text_id('cuts')
     AND (laplace_parts(c.path))[1]=laplace_text_id('cut')
 ),
 scenes AS MATERIALIZED (
   SELECT c.cut_no,c.cut, sc.n AS scene, laplace_parts(s.path) AS parts,
          EXISTS (SELECT FROM unnest((laplace_parts(s.path))[3:]) AS d(id)
                  JOIN physicality f ON f.entity=d.id
                  WHERE (laplace_parts(f.path))[1]=laplace_text_id('story year')) AS dated
   FROM cuts c JOIN physicality t ON t.entity=c.timeline
   CROSS JOIN LATERAL unnest((laplace_parts(t.path))[2:]) WITH ORDINALITY AS sc(id,n)
   JOIN physicality s ON s.entity=sc.id
   WHERE (laplace_parts(t.path))[1]=laplace_text_id('timeline')
     AND (laplace_parts(s.path))[1]=laplace_text_id('scene')
 ),
 beats AS MATERIALIZED (
   SELECT s.cut_no,s.cut,s.scene,line.n AS beat,line.id,laplace_parts(o.path) AS parts
   FROM scenes s JOIN physicality b ON b.entity=s.parts[cardinality(s.parts)]
   CROSS JOIN LATERAL unnest((laplace_parts(b.path))[2:]) WITH ORDINALITY AS line(id,n)
   JOIN physicality o ON o.entity=line.id
   WHERE (laplace_parts(b.path))[1]=laplace_text_id('beats')
 ),
 testimony AS MATERIALIZED (
   SELECT DISTINCT claim FROM laplace_testimony(ARRAY(SELECT DISTINCT id FROM beats),ARRAY[:'witness'::blake3])
   WHERE source=:'witness'::blake3 AND score=1
 ),
 accounts AS MATERIALIZED (
   SELECT b.cut_no,b.cut,b.scene,b.beat,b.id,b.parts[1] AS event,laplace_text(b.parts[2]) AS mode,
          b.parts[3] AS relation,laplace_parts(p.path) AS triple
   FROM beats b JOIN testimony t ON t.claim=b.id
   JOIN physicality p ON p.entity=b.parts[3]
   WHERE cardinality(b.parts)=3 AND b.parts[2] IN
    (laplace_text_id('Says'),laplace_text_id('Retells'),laplace_text_id('Shows'),laplace_text_id('Denies'))
 ),
 fields AS MATERIALIZED (
   SELECT DISTINCT a.event,laplace_parts(v.path) AS parts
   FROM accounts a JOIN physicality e ON e.entity=a.event
   CROSS JOIN LATERAL unnest((laplace_parts(e.path))[2:]) AS child(id)
   JOIN physicality v ON v.entity=child.id
   WHERE (laplace_parts(v.path))[1] IN (laplace_text_id('cites'),laplace_text_id('citation'),laplace_text_id('text'),
                                      laplace_text_id('story year'),laplace_text_id('delivery'),laplace_text_id('demonstrates'))
 ),
 -- Read only witnessed events, never the editor snapshot or its answers.
 -- The mark in any role can occur in a different role at a later encounter.
 patterns AS MATERIALIZED (
   SELECT a.*,a.triple[1] AS system,laplace_parts(m.path) AS marks,
          laplace_text(y.parts[2])::bigint AS yr, d.parts[2] AS demonstration
   FROM accounts a JOIN physicality m ON m.entity=a.triple[3]
   LEFT JOIN fields y ON y.event=a.event AND y.parts[1]=laplace_text_id('story year')
   LEFT JOIN fields d ON d.event=a.event AND d.parts[1]=laplace_text_id('demonstrates')
   WHERE a.mode='Shows' AND a.triple[2]=laplace_text_id('presents')
     AND cardinality(laplace_parts(m.path))=3
 ),
 receipts AS MATERIALIZED (
   SELECT DISTINCT f.event,(laplace_parts(p.path))[1] AS person
   FROM fields f CROSS JOIN LATERAL unnest(f.parts[3:]) AS item(id)
   JOIN physicality p ON p.entity=item.id
   WHERE EXISTS (SELECT FROM patterns) AND f.parts[1]=laplace_text_id('delivery')
     AND laplace_text((laplace_parts(p.path))[2]) IN
       ('Understands','Communicates','Speaks','Hears','Feels','Sees')
 ),
 encountered AS MATERIALIZED (
   SELECT s.*,r.person,laplace_text((laplace_parts(p.path))[2]) AS reader
   FROM patterns s JOIN receipts r ON r.event=s.event
   JOIN physicality p ON p.entity=r.person
   WHERE (laplace_parts(p.path))[1]=laplace_text_id('performer')
 ),
 pairs AS MATERIALIZED (
   SELECT s.cut_no,s.yr,s.scene,s.beat,s.person,s.system,s.marks[n] AS mark,
          x.triple[n] AS term,s.id AS lesson,x.id AS example
   FROM encountered s JOIN accounts x ON x.cut_no=s.cut_no AND x.id=s.demonstration
   JOIN receipts r ON r.event=x.event AND r.person=s.person
   CROSS JOIN generate_series(1,3) AS idx(n)
   WHERE x.mode IN ('Says','Shows')
 ),
 slots AS MATERIALIZED (
   SELECT s.cut_no,s.id,s.person,s.reader,n,laplace_text(s.marks[n]) AS mark,
          CASE WHEN count(DISTINCT p.term)=1 THEN min(laplace_text(p.term)) END AS term,
          count(DISTINCT p.term) AS meanings,
          jsonb_agg(DISTINCT jsonb_build_array(p.example::text,p.lesson::text)) FILTER(WHERE p.lesson IS NOT NULL) AS proofs
   FROM encountered s CROSS JOIN generate_series(1,3) AS idx(n)
   LEFT JOIN pairs p ON p.cut_no=s.cut_no AND p.person=s.person AND p.system=s.system AND p.mark=s.marks[n]
      AND ((p.yr,p.scene,p.beat)<(s.yr,s.scene,s.beat)
       OR (p.yr IS NULL AND s.yr IS NULL AND (p.scene,p.beat)<(s.scene,s.beat)
           AND (p.scene=s.scene OR NOT EXISTS (SELECT FROM scenes z WHERE z.cut_no=s.cut_no AND z.dated))))
   GROUP BY s.cut_no,s.id,s.person,s.reader,n,s.marks
 ),
 readings AS MATERIALIZED (
   SELECT cut_no,id,person,reader,
          CASE WHEN bool_and(meanings=1) THEN string_agg(term,' ' ORDER BY n) END AS meaning,
          jsonb_agg(jsonb_build_object('mark',mark,'meanings',meanings,'term',term,'proofs',proofs) ORDER BY n) AS parts
   FROM slots GROUP BY cut_no,id,person,reader
 )
 SELECT jsonb_build_object(
   'registered',EXISTS(SELECT 1 FROM registered),
   'accounts',(SELECT count(*) FROM testimony),
   'lines',coalesce((SELECT jsonb_agg(jsonb_build_object(
      'cut',a.cut,'scene',a.scene,'beat',a.beat,'id',a.id::text,'mode',a.mode,
      'relation',a.relation::text,'triple',jsonb_build_array(laplace_text(a.triple[1]),laplace_text(a.triple[2]),laplace_text(a.triple[3])),
      'text',(SELECT laplace_text(parts[2]) FROM fields WHERE event=a.event AND parts[1]=laplace_text_id('text')),
      'source',(SELECT parts[2]::text FROM fields WHERE event=a.event AND parts[1]=laplace_text_id('cites')),
      'year',(SELECT laplace_text(parts[2]) FROM fields WHERE event=a.event AND parts[1]=laplace_text_id('story year')),
      'delivery',(SELECT laplace_text(parts[2]) FROM fields WHERE event=a.event AND parts[1]=laplace_text_id('delivery')),
      'readings',(SELECT jsonb_agg(jsonb_build_object('reader',reader,'meaning',meaning,'parts',parts) ORDER BY reader)
                  FROM readings r WHERE r.cut_no=a.cut_no AND r.id=a.id),
      'citation',(SELECT laplace_text(parts[3]) FROM fields WHERE event=a.event AND parts[1]=laplace_text_id('citation'))
   ) ORDER BY a.cut,a.scene,a.beat) FROM accounts a),'[]'::jsonb));
