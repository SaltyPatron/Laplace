using Npgsql;

namespace Laplace.Data.Writer;

public sealed record StoryMatch(string Subject, string Relation, string Value, string Claim,
    string? Via, long Witnesses, string? Sources);
public sealed record StoryWord(string Text, string Language, long Witnesses);
public sealed record StoryProof(string Subject, string Relation, string Target, string Claim, string? Statement);
public sealed record ResearchResult(StoryMatch[] Matches, StoryWord[] Translations, string[] Suggestions);

// Research and draft composition perform reads. EditionStore handles explicit publication.
public sealed class StoryResearch(WriterRuntime runtime)
{
    public sealed record Reading(int Sentence, string Passage, string Disposition, string Witness,
        string? Subject, string? Predicate, string? Target, string? Relation,
        string? Context, string[] Evidence, string? Example, string[] DeclaredNames);

    public async Task<List<Reading>> ReadPassageAsync(string passage, string[] names, CancellationToken ct)
    {
        await using var db = await runtime.Open(ct);
        // The caller cannot nominate an unrelated author's manuscript as grammar.
        const string sql = """
            SELECT r.sentence, r.passage, r.disposition, w.witness::text,
                   r.subject, r.predicate, r.object_text, r.relation::text, r.context::text,
                   r.evidence::text[], laplace_text((laplace_parts(p.path))[1]), r.declared_names
            FROM laplace_witnesses_named() w
            CROSS JOIN LATERAL laplace_named_predications(@passage,w.witness,@names) r
            LEFT JOIN physicality p ON p.entity=r.context
            WHERE w.name='Universal Dependencies treebanks' AND w.trust>0
            ORDER BY r.sentence, w.witness
            """;
        await using var cmd = new NpgsqlCommand(sql, db);
        cmd.Parameters.AddWithValue("passage", passage);
        cmd.Parameters.AddWithValue("names", names);
        var results = new List<Reading>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            string? Optional(int n) => reader.IsDBNull(n) ? null : reader.GetString(n);
            results.Add(new(reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                Optional(4), Optional(5), Optional(6), Optional(7), Optional(8),
                reader.IsDBNull(9) ? [] : reader.GetFieldValue<string[]>(9), Optional(10), reader.GetFieldValue<string[]>(11)));
        }
        return results;
    }

    public sealed record Cue(string Text, string Id);

    // A cue is an exact topic hit, never a verdict about the question.
    public async Task<List<Cue>> RecallAsync(string question, string[] topics, CancellationToken ct)
    {
        await using var db = await runtime.Open(ct);
        const string sql = """
            SELECT DISTINCT topic, s.id::text FROM laplace_segments(@question) s
            JOIN unnest(@topics) topic ON s.id=laplace_text_id(topic)
            WHERE NOT s.id=ANY(laplace_separator_ids())
            """;
        await using var cmd = new NpgsqlCommand(sql, db);
        cmd.Parameters.AddWithValue("question", question);
        cmd.Parameters.AddWithValue("topics", topics);
        var found = new List<Cue>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) found.Add(new(reader.GetString(0), reader.GetString(1)));
        return found;
    }

    public async Task<StoryProof> ComposeAsync(string subject, string predicate, string target, string? speaker, string verb, CancellationToken ct)
    {
        await using var db = await runtime.Open(ct);
        const string sql = """
            SELECT s::text, p::text, t::text, fact::text,
              CASE WHEN @speaker <> '' THEN laplace_compose(ARRAY[laplace_text_id(@speaker),laplace_text_id(@verb),fact])::text END
            FROM laplace_text_id(@s) s, laplace_text_id(@p) p, laplace_text_id(@t) t,
            LATERAL laplace_compose(ARRAY[s,p,t]) fact
            """;
        await using var cmd = new NpgsqlCommand(sql, db);
        cmd.Parameters.AddWithValue("s", subject);
        cmd.Parameters.AddWithValue("p", predicate);
        cmd.Parameters.AddWithValue("t", target);
        cmd.Parameters.AddWithValue("speaker", speaker ?? "");
        cmd.Parameters.AddWithValue("verb", verb);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct) || r.IsDBNull(3)) throw new InvalidOperationException("Composition failed.");
        return new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4));
    }

    public async Task<ResearchResult> QueryAsync(string term, bool eventQuery, CancellationToken ct)
    {
        await using var db = await runtime.Open(ct);
        const string actions = """
            SELECT subject_label,relation_label,object_label,encode(claim_id,'hex'),NULL::text,witnesses,sources_csv
            FROM laplace_entity_claims(ARRAY[laplace_text_id(@term)::bytea],1::smallint,96,true,true,512)
            WHERE relation_label = ANY(ARRAY['xNeed','xIntent','xWant','oWant','xEffect','oEffect','xReact','oReact','xAttr','HinderedBy','isBefore','isAfter','Causes'])
            AND object_label <> 'none' AND subject_id = laplace_text_id(@term)::bytea
            """;
        const string lexical = """
            SELECT subject_label,relation_label,target_label,encode(claim,'hex'),encode(via_claim,'hex'),witnesses,NULL::text
            FROM laplace_lexical_resolve(laplace_text_id(@term)::bytea,ARRAY['definition','example','hypernym'],24,420)
            """;
        var rows = new List<StoryMatch>();
        await using (var cmd = new NpgsqlCommand(eventQuery ? actions : lexical, db))
        {
            cmd.Parameters.AddWithValue("term", term);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                rows.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
                    r.IsDBNull(4) ? null : r.GetString(4), r.GetInt64(5), r.IsDBNull(6) ? null : r.GetString(6)));
        }
        var words = new List<StoryWord>();
        var suggestions = new List<string>();
        if (!eventQuery)
        {
            await using var cmd = new NpgsqlCommand("SELECT translation, language, witnesses FROM laplace_lexical_translations(@term,256)", db);
            cmd.Parameters.AddWithValue("term", term);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) words.Add(new(r.GetString(0), r.GetString(1), r.GetInt64(2)));
        }
        else if (rows.Count == 0)
        {
            // Candidate event labels are never evidence. The selected event must pass the exact subject probe above.
            const string related = """
                SELECT content FROM laplace_text_batch(ARRAY(SELECT entity FROM
                laplace_holders(ARRAY[laplace_text_id(@term)],ARRAY[laplace_text_id('PersonX')],true,-1::smallint,1024,3::smallint)
                WHERE entity IS NOT NULL LIMIT 16))
                """;
            await using var cmd = new NpgsqlCommand(related, db);
            cmd.Parameters.AddWithValue("term", term);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) if (!r.IsDBNull(0)) suggestions.Add(r.GetString(0));
        }
        return new([.. rows], [.. words], [.. suggestions]);
    }
}
