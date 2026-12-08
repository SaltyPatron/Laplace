using Laplace.Api.Contracts;
using Laplace.Chess.Service;
using Laplace.Engine.Core;
using Laplace.Data;

namespace Laplace.Endpoints.OpenAICompat;

/// <summary>
/// Per-band leaderboards, entity verdict records, and head-to-head matchups over consensus.
/// The comparator is chosen from each entity's stored type: two Chess_Player entities are
/// compared by their result standing and pairing cell; everything else by contrast.
/// </summary>
internal sealed partial class SubstrateClient
{
    /// <summary>Top consensus edges per salience band, fully labeled.</summary>
    public Task<IReadOnlyList<BandLeaders>> LeadersAsync(int[] bands, int perBand, CancellationToken ct) =>
        LeadersAsync(bands, perBand, null, ct);

    /// <summary>Top consensus edges per salience band, fully labeled in the preferred language.</summary>
    public async Task<IReadOnlyList<BandLeaders>> LeadersAsync(int[] bands, int perBand, string? preferredLang, CancellationToken ct)
    {
        var claims = await NpgsqlSubstrateReads.ClaimLeadersNamedAsync(
            _dataSource, bands, perBand, preferredLang, ct, TranslateSubstrateError).ConfigureAwait(false);
        return claims.GroupBy(r => new { r.Band, r.BandName }).OrderBy(g => g.Key.Band)
            .Select(g =>
            {
                var claimRows = g.Where(r => r.ClaimId is not null).Select(r => new ClaimLeaderRow(
                    r.ClaimId!,
                    System.Text.Json.JsonSerializer.Deserialize<ClaimLeaderPart[]>(r.Parts!)
                        ?? throw new InvalidDataException("Claim leaders returned no ordered constituents."),
                    r.Confidence!.Value,
                    r.Witnesses!.Value,
                    r.Trajectory!)).ToArray();

                var edgeRows = claimRows
                    .Where(static c => c.Parts.Count >= 2)
                    .Select(static c =>
                    {
                        var subj = c.Parts[0];
                        var obj = c.Parts[^1];
                        var relLabel = c.Parts.Count >= 3
                            ? (c.Parts[1].Label ?? c.Parts[1].Id)
                            : "member";
                        return new LeaderRow(
                            SubjectId: subj.Id,
                            Subject: string.IsNullOrWhiteSpace(subj.Label) ? subj.Id : subj.Label,
                            Relation: relLabel,
                            ObjectId: obj.Id,
                            Object: string.IsNullOrWhiteSpace(obj.Label) ? obj.Id : obj.Label,
                            EffMu: (decimal)c.Confidence,
                            Witnesses: c.Witnesses);
                    })
                    .ToArray();

                return new BandLeaders(g.Key.Band, g.Key.BandName, edgeRows, claimRows);
            }).ToList();
    }

    /// <summary>
    /// The entity's edges counted by verdict class. epistemic_status assigns the classes
    /// and groups the counts server-side; nothing is re-derived from μ here.
    /// </summary>
    public async Task<EntityRecordResponse?> EntityRecordAsync(string idHex, CancellationToken ct)
    {
        if (TryParseIdHex(idHex) is not { } id) return null;
        var (c, x, f, t) = await NpgsqlSubstrateReads.EntityRecordAsync(_dataSource, id, ct, TranslateSubstrateError);
        return new EntityRecordResponse("entity.record", idHex.ToLowerInvariant(), c, x, f, t);
    }

    /// <summary>The fast half of a matchup: both cards plus a type-appropriate tape.</summary>
    public async Task<MatchupResponse?> MatchupAsync(string xRef, string yRef, CancellationToken ct)
    {
        var resolved = await ResolveTopicsAsync([xRef, yRef], ct).ConfigureAwait(false);
        var x = resolved[0];
        var y = resolved[1];
        if (x is null || y is null) return null;

        var xHex = Convert.ToHexString(x.Value.Id).ToLowerInvariant();
        var yHex = Convert.ToHexString(y.Value.Id).ToLowerInvariant();

        var tapeTask = TapeAsync(x.Value.Id, y.Value.Id, ct);
        var xSideTask = SideAsync(xHex, x.Value.Id, x.Value.Label, ct);
        var ySideTask = SideAsync(yHex, y.Value.Id, y.Value.Label, ct);
        await Task.WhenAll(tapeTask, xSideTask, ySideTask).ConfigureAwait(false);

        return new MatchupResponse("matchup", xSideTask.Result, ySideTask.Result, tapeTask.Result);
    }

    public Task<ResponseFieldResponse?> ResponseFieldAsync(
        string xRef, string yRef, int fanout, int nearest, CancellationToken ct)
        => ReadComparisonAsync(xRef, yRef, fanout, nearest, false, null, ct);

    public Task<ResponseFieldResponse?> ResponseFieldAsync(
        string xRef, string yRef, int fanout, int nearest, string? preferredLang, CancellationToken ct)
        => ReadComparisonAsync(xRef, yRef, fanout, nearest, false, preferredLang, ct);

    public Task<ResponseFieldResponse?> LexiconAsync(string xRef, string? yRef, CancellationToken ct)
        => ReadComparisonAsync(xRef, yRef, 0, 0, true, null, ct);

    public Task<ResponseFieldResponse?> LexiconAsync(string xRef, string? yRef, string? preferredLang, CancellationToken ct)
        => ReadComparisonAsync(xRef, yRef, 0, 0, true, preferredLang, ct);

    private async Task<ResponseFieldResponse?> ReadComparisonAsync(
        string xRef, string? yRef, int fanout, int nearest, bool lexical, string? preferredLang, CancellationToken ct)
    {
        var roots = await ResolveTopicsAsync(yRef is null ? [xRef] : [xRef,yRef], ct).ConfigureAwait(false);
        if (roots.Any(root => root is null)) return null;
        await using var connection = await _dataSourceReadOnly.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var snapshot = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct).ConfigureAwait(false);
        var occurrences = roots.Select(root => root!.Value.Id).ToArray();
        var rows = lexical
            ? await NpgsqlSubstrateReads.LexiconFieldAsync(connection, occurrences, ct, preferredLang).ConfigureAwait(false)
            : await NpgsqlSubstrateReads.ResponseFieldAsync(connection, occurrences, fanout, nearest, ct, preferredLang).ConfigureAwait(false);
        // These are query criteria over recorded predicate content. No corpus
        // name, corpus identity, or corpus-specific traversal is selected here.
        var relations = await NpgsqlSubstrateReads.LexiconRelationsAsync(connection,
            rows.Where(row => row.Relation is not null).Select(row => row.Relation!)
                .DistinctBy(id => Convert.ToHexStringLower(id)).ToArray(),
            ["definition", "definitions", "definition of the synset", "synset gloss", "skos:definition", "short definition", "gloss", "example", "examples", "example sentence"],ct).ConfigureAwait(false);
        HashSet<string>? unresolved=null;
        if (lexical && roots.Count == 1)
            (rows,unresolved) = await DescribeLexiconReferencesAsync(connection,rows,relations,ct).ConfigureAwait(false);
        await snapshot.CommitAsync(ct).ConfigureAwait(false);
        return ProjectLexiconField(rows,relations,lexical,fanout,nearest,roots.Count==1,unresolved,occurrences);
    }

    private static async Task<ResponseFieldResponse> ReadLexiconEntryAsync(
        global::Npgsql.NpgsqlConnection connection, byte[] id, string? preferredLang, CancellationToken ct)
    {
        var rows=await NpgsqlSubstrateReads.LexiconFieldAsync(connection,[id],ct,preferredLang).ConfigureAwait(false);
        var relations=await NpgsqlSubstrateReads.LexiconRelationsAsync(connection,
            rows.Where(row=>row.Relation is not null).Select(row=>row.Relation!).DistinctBy(value=>Convert.ToHexStringLower(value)).ToArray(),
            ["definition","definitions","definition of the synset","synset gloss","skos:definition","short definition","gloss","example","examples","example sentence"],ct).ConfigureAwait(false);
        var (described,unresolved) = await DescribeLexiconReferencesAsync(connection,rows,relations,ct).ConfigureAwait(false);
        return ProjectLexiconField(described,relations,true,0,0,true,unresolved,[id]);
    }

    // A source address is useful for inspection, but is not a description.
    // Resolve it through witnessed definitions without changing its identity.
    private static bool IsEncodedLexiconReference(string? label,byte[]? id)
        => !string.IsNullOrWhiteSpace(label) && (
            Uri.TryCreate(label,UriKind.Absolute,out _)
            || (label.Length==32 && label.All(char.IsAsciiHexDigit))
            || (id is not null && label.Equals(Convert.ToHexStringLower(id),StringComparison.OrdinalIgnoreCase)));

    // This selects candidates for a recorded-description lookup only. It does
    // not assign identity, discard a name, or interpret an assertion.
    private static bool MayBeLexiconReference(string? label,byte[]? id)
        => IsEncodedLexiconReference(label,id) || (!string.IsNullOrWhiteSpace(label)
            && System.Text.RegularExpressions.Regex.IsMatch(label,@"^\w{1,12}[-_.:]?\d{2,}[-\w.]*$"));

    private static bool IsReadableLexiconValue(string? label,byte[]? id)
        => !string.IsNullOrWhiteSpace(label) && label.Any(char.IsLetter)
           && !IsEncodedLexiconReference(label,id);

    private static async Task<(IReadOnlyList<NpgsqlSubstrateReads.ResponseFieldRow> Rows,HashSet<string> Unresolved)> DescribeLexiconReferencesAsync(
        global::Npgsql.NpgsqlConnection connection,IReadOnlyList<NpgsqlSubstrateReads.ResponseFieldRow> rows,
        IReadOnlyList<NpgsqlSubstrateReads.LexiconRelationRow> relations,CancellationToken ct)
    {
        var descriptive=relations.Where(row=>row.Descriptive).Select(row=>Convert.ToHexStringLower(row.Id)).ToHashSet();
        var labels=rows.Where(row=>row.Anchor is not null && row.Outbound==true && row.Textual && row.Matches>0 && row.Relation is not null
                && descriptive.Contains(Convert.ToHexStringLower(row.Relation)) && IsReadableLexiconValue(row.Label,row.Entity))
            .OrderByDescending(row=>row.Rating-row.Deviation*2)
            .DistinctBy(row=>Convert.ToHexStringLower(row.Anchor!))
            .ToDictionary(row=>Convert.ToHexStringLower(row.Anchor!),row=>row.Label);
        var references=rows.SelectMany(row=>new[]{(Id:row.Entity,Label:(string?)row.Label),(Id:row.Anchor,Label:row.AnchorLabel)})
            .Where(item=>item.Id is not null && MayBeLexiconReference(item.Label,item.Id)
                && !labels.ContainsKey(Convert.ToHexStringLower(item.Id)))
            .Select(item=>item.Id!).DistinctBy(Convert.ToHexStringLower).ToArray();
        var descriptions=await NpgsqlSubstrateReads.LexiconDescriptionsAsync(connection,references,ct).ConfigureAwait(false);
        var identifiers=descriptions.Where(row=>row.Identifier).Select(row=>Convert.ToHexStringLower(row.Id)).ToHashSet();
        foreach(var description in descriptions.Where(row=>IsReadableLexiconValue(row.Label,row.Id)))
            labels.TryAdd(Convert.ToHexStringLower(description.Id),description.Label!);
        bool NeedsDescription(string? label,byte[] id)=>MayBeLexiconReference(label,id)||identifiers.Contains(Convert.ToHexStringLower(id));
        var described=rows.Select(row=>row with {
            Label=NeedsDescription(row.Label,row.Entity) && labels.TryGetValue(Convert.ToHexStringLower(row.Entity),out var label)?label:row.Label,
            AnchorLabel=row.Anchor is not null && NeedsDescription(row.AnchorLabel,row.Anchor)
                && labels.TryGetValue(Convert.ToHexStringLower(row.Anchor),out var anchor)?anchor:row.AnchorLabel
        }).ToArray();
        // Older admissions can predate explicit identifier-family annotations.
        // Unresolved encoded addresses remain in Rows for source inspection.
        identifiers.UnionWith(rows.SelectMany(row=>new[]{(Id:row.Entity,Label:(string?)row.Label),(Id:row.Anchor,Label:row.AnchorLabel)})
            .Where(item=>item.Id is not null && item.Label is not null
                && System.Text.RegularExpressions.Regex.IsMatch(item.Label,@"^\w{1,12}[-_.:]?\d{4,}[-\w.]*$"))
            .Select(item=>Convert.ToHexStringLower(item.Id!)));
        identifiers.ExceptWith(labels.Keys);
        return (described,identifiers);
    }

    private static string ReadableRelation(string relation)
        => System.Text.RegularExpressions.Regex.Replace(relation.Replace('_',' '),"(?<=[a-z])(?=[A-Z])"," ").ToLowerInvariant();

    private static ResponseFieldResponse ProjectLexiconField(
        IReadOnlyList<NpgsqlSubstrateReads.ResponseFieldRow> rows,
        IReadOnlyList<NpgsqlSubstrateReads.LexiconRelationRow> relations,
        bool lexical,int fanout,int nearest,bool singleEntity,HashSet<string>? unresolved=null,IReadOnlyList<byte[]>? roots=null)
    {
        var byRelation = relations.ToDictionary(row => Convert.ToHexStringLower(row.Id));
        static string? Hex(byte[]? id) => id is null ? null : Convert.ToHexStringLower(id);
        var compared = rows.Where(row => row.Route == 0 && row.Via is not null && row.Relation is not null && row.Matches>0
                && (byRelation[Hex(row.Relation)!].Canonical is not null || byRelation[Hex(row.Relation)!].Textual)
                && (singleEntity
                    ? row.Textual && !byRelation[Hex(row.Relation)!].Descriptive && IsReadableLexiconValue(row.Label,row.Entity)
                      && (byRelation[Hex(row.Relation)!].Canonical is not null || IsReadableLexiconValue(row.RelationLabel,row.Relation)) && row.Targets.Length == 0
                      && !(unresolved?.Contains(Hex(row.Entity)!)??false)
                      && !(unresolved?.Contains(Hex(row.Anchor)!)??false)
                    : row.Anchors.Any(side => row.Targets.Any(target => target != side)))).ToArray();
        var comparedClaims = compared.SelectMany(row => row.BindingClaims).Select(id => Hex(id)!).ToHashSet();
        var comparedEntities = compared.SelectMany(row => new[] { Hex(row.Anchor),Hex(row.Entity) }).ToHashSet();
        var readings = rows.Where(row => row.Route == 0 && row.Outbound == true && row.Via is not null && row.Textual
                && row.Matches>0 && row.Relation is not null && row.Label != Hex(row.Entity) && row.Label.Any(char.IsLetter)
                && byRelation[Hex(row.Relation)!].Descriptive)
            .OrderByDescending(row => comparedEntities.Contains(Hex(row.Anchor)) || row.BindingClaims.Any(id => comparedClaims.Contains(Hex(id)!)))
            .ThenByDescending(row => row.Rating!.Value-2*row.Deviation!.Value)
            .SelectMany(row => row.ReadingOrigins.Select(side => new LexiconReading(side,row.Label,
                row.RelationLabel!,row.AnchorLabel!,
                row.BindingClaims.Append(row.Via!).Select(id => Hex(id)!).Distinct().ToArray(),
                row.Witnesses,row.Rating!.Value-2*row.Deviation!.Value,Hex(row.Anchor))))
            .DistinctBy(row => (row.Side,row.Text)).ToArray();
        var rootIds=roots?.Select(id=>Hex(id)!).ToHashSet();
        var connections = compared
            .OrderByDescending(row=>rootIds?.Contains(Hex(row.Anchor)!)??false)
            .ThenByDescending(row=>row.Rating-2*row.Deviation)
            .ThenBy(row=>row.RelationLabel,StringComparer.Ordinal).ThenBy(row=>row.Label,StringComparer.Ordinal)
            .DistinctBy(row => Hex(row.Via))
            .Select(row =>
            {
                bool dualMember = row.Anchor is not null && row.Relation is not null && row.Anchor.AsSpan().SequenceEqual(row.Relation);
                var metadata=byRelation[Hex(row.Relation)!];
                var from=row.Outbound==true?(row.AnchorLabel!,Hex(row.Anchor)):(row.Label,Hex(row.Entity));
                var to=row.Outbound==true?(row.Label,Hex(row.Entity)):(row.AnchorLabel!,Hex(row.Anchor));
                if(!dualMember && metadata.Canonical is not null && metadata.Inverse)(from,to)=(to,from);
                return new LexiconConnection(dualMember ? "member" : ReadableRelation(metadata.Canonical??row.RelationLabel!),
                    Hex(row.Via)!,from.Item1,to.Item1,row.Witnesses,from.Item2,to.Item2);
            }).ToArray();
        return new(lexical ? "lexicon" : "response.field", 2, fanout, nearest, rows.Select(row =>
        {
            if (row.Route == 0 && row.Via is null)
                throw new InvalidDataException("A Native relation response has no bound claim identity.");
            bool dualMember = row.Route == 0 && row.Anchor is not null && row.Relation is not null && row.Anchor.AsSpan().SequenceEqual(row.Relation);
            return new ResponseFieldEntry(row.Round, row.Occurrence, Hex(row.Anchor), row.AnchorLabel,
                Hex(row.Entity)!, row.Label,
                row.Route switch { 0 => "relation", 1 => "containment", 2 => "shape", _ => throw new InvalidDataException("Unknown Native coupling route.") },
                Hex(row.Via), dualMember ? null : Hex(row.Relation), dualMember ? "member" : row.RelationLabel, row.Rating, row.Deviation, row.Volatility,
                row.Matches, row.Witnesses, row.Distance, row.Outbound);
        }).ToArray(),readings,connections);
    }

    private async Task<MatchupSide> SideAsync(
        string hex, byte[] id, string label, CancellationToken ct)
    {
        var recordTask = EntityRecordAsync(hex, ct);
        var factsTask = NpgsqlSubstrateReads.SalientFactsAsync(
            _dataSource, id, 6, ct, TranslateSubstrateError);
        await Task.WhenAll(recordTask, factsTask).ConfigureAwait(false);
        return new MatchupSide(hex, label,
            recordTask.Result ?? new EntityRecordResponse("entity.record", hex, 0, 0, 0, 0),
            [.. factsTask.Result.Select(f => new SalientFactRow(f.Type, f.Fact, f.EffMu, f.Witnesses))]);
    }

    private async Task<IReadOnlyList<TapeRow>> TapeAsync(byte[] x, byte[] y, CancellationToken ct)
    {
        var rows = await NpgsqlSubstrateReads.ContrastAsync(_dataSource, x, y, 60, ct, TranslateSubstrateError);
        return [.. rows.Select(r => new TapeRow(r.Holder, r.Type, r.Fact, r.Mu))];
    }

    /// <summary>
    /// The relation verdict between two references, from relation_summary.
    /// </summary>
    public async Task<MatchupVerdictResponse?> MatchupVerdictAsync(string xRef, string yRef, CancellationToken ct)
    {
        var resolved = await ResolveTopicsAsync([xRef, yRef], ct).ConfigureAwait(false);
        var x = resolved[0];
        var y = resolved[1];
        if (x is null || y is null) return null;

        var s = await NpgsqlSubstrateReads.RelationSummaryAsync(_dataSource, x.Value.Id, y.Value.Id, ct, TranslateSubstrateError);
        return new MatchupVerdictResponse("matchup.verdict",
            s?.Relation, s?.Plane, s?.Mu, s?.Usage, s?.Geodesic, s?.Verdict);
    }

    /// <summary>
    /// A source's roster: a bounded sample of what it witnessed, fully labeled.
    /// </summary>
    public async Task<IReadOnlyList<SourceRosterRow>> SourceRosterAsync(byte[] sourceId, int limit, CancellationToken ct)
    {
        var rows = await NpgsqlSubstrateReads.SourceRosterAsync(_dataSource, sourceId, limit, ct, TranslateSubstrateError);
        return [.. rows.Select(r => new SourceRosterRow(r.SubjectIdHex, r.Subject, r.Relation, r.ObjectIdHex, r.Object, r.Observations))];
    }
}
