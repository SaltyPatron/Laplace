using System.Text;
using Laplace.Engine.Core;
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
    // The Writer event lens. Send exact identities with the request so the
    // substrate selects eligible claims before scoring and realizing a page.
    private static readonly byte[][] EventRelations = new[]
    {
        "xNeed", "xIntent", "xWant", "oWant", "xEffect", "oEffect", "xReact",
        "oReact", "xAttr", "HinderedBy", "isBefore", "isAfter", "Causes"
    }.Select(name => Hash128.Text(name).ToBytes()).ToArray();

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
    public Task<List<Cue>> RecallAsync(string question, string[] topics, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var found = new List<Cue>();
        if (string.IsNullOrEmpty(question) || topics.Length == 0) return Task.FromResult(found);
        var segments = TextDecomposer.WordSegments(Encoding.UTF8.GetBytes(question));
        if (segments.Length == 0) return Task.FromResult(found);
        var segIds = new HashSet<Hash128>(segments.Select(s => s.Id));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var topic in topics)
        {
            if (string.IsNullOrEmpty(topic) || !seen.Add(topic)) continue;
            var tid = Hash128.Text(topic);
            if (segIds.Contains(tid)) found.Add(new(topic, tid.ToHex()));
        }
        return Task.FromResult(found);
    }

    public Task<StoryProof> ComposeAsync(string subject, string predicate, string target, string? speaker, string verb, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var s = Hash128.Text(subject);
        var p = Hash128.Text(predicate);
        var t = Hash128.Text(target);
        var fact = Hash128.Merkle(0, [s, p, t]);
        string? account = !string.IsNullOrEmpty(speaker)
            ? Hash128.Merkle(0, [Hash128.Text(speaker), Hash128.Text(verb), fact]).ToHex()
            : null;
        return Task.FromResult(new StoryProof(s.ToHex(), p.ToHex(), t.ToHex(), fact.ToHex(), account));
    }

    public async Task<ResearchResult> QueryAsync(string term, bool eventQuery, CancellationToken ct)
    {
        await using var db = await runtime.Open(ct);
        var termHash = Hash128.Text(term);
        var termBytes = termHash.ToBytes();
        const string actions = """
            SELECT subject_label,relation_label,object_label,encode(claim_id,'hex'),NULL::text,witnesses,sources_csv
            FROM laplace_entity_claims(ARRAY[@termId],1::smallint,96,true,true,512,@relations,ARRAY[@absent])
            """;
        const string lexical = """
            SELECT subject_label,relation_label,target_label,encode(claim,'hex'),encode(via_claim,'hex'),witnesses,NULL::text
            FROM laplace_lexical_resolve(@termId,ARRAY['definition','example','hypernym'],24,420)
            """;
        var rows = new List<StoryMatch>();
        await using (var cmd = new NpgsqlCommand(eventQuery ? actions : lexical, db))
        {
            cmd.Parameters.AddWithValue("termId", termBytes);
            if (eventQuery)
            {
                cmd.Parameters.AddWithValue("relations", EventRelations);
                cmd.Parameters.AddWithValue("absent", Hash128.Text("none").ToBytes());
            }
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
                laplace_holders(ARRAY[@termHex::blake3],ARRAY[@personX::blake3],false,-1::smallint,-1,3::smallint)
                WHERE entity IS NOT NULL ORDER BY tier, entity LIMIT 16)) ORDER BY i
                """;
            await using var cmd = new NpgsqlCommand(related, db);
            cmd.Parameters.AddWithValue("termHex", termHash.ToHex());
            cmd.Parameters.AddWithValue("personX", Hash128.Text("PersonX").ToHex());
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) if (!r.IsDBNull(0)) suggestions.Add(r.GetString(0));
        }
        return new([.. rows], [.. words], [.. suggestions]);
    }
}
