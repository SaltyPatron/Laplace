-- Check both endpoints in the *same* observed UD record. A source of
-- syntax must not be credited with the author's recombined relation.
WITH readings AS MATERIALIZED (
  SELECT claim,context,score FROM laplace_testimony(:'arcs'::blake3[], ARRAY[:'source'::blake3])
  WHERE source=:'source'::blake3 AND context=:'context'::blake3 AND score=1
), roles AS (
  SELECT laplace_parts(p.path) AS parts FROM readings r JOIN physicality p ON p.entity=r.claim
)
SELECT jsonb_build_object(
  'heads',(SELECT jsonb_agg(jsonb_build_array(laplace_text(parts[2]),laplace_text(parts[3])) ORDER BY laplace_text(parts[2])) FROM roles),
  'direct',(SELECT count(*) FROM attestation WHERE witness=:'source'::blake3 AND claim=:'relation'::blake3),
  'missing',(SELECT count(*) FROM unnest(:'evidence'::blake3[]) t(id) WHERE NOT EXISTS
      (SELECT FROM attestation WHERE witness=:'source'::blake3 AND claim=t.id AND score=1)),
  'unsupported',(SELECT count(*) FROM laplace_predications('Iris carries the blue ledger.',:'relation'::blake3) WHERE relation IS NOT NULL)
);
