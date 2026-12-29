using Laplace.Api.Contracts;
using Laplace.Chess.Service;
using Laplace.Engine.Core;
using Laplace.Data;
using Snapshot = Laplace.Engine.Core.LaplaceEngineAbi.EntitySnapshot;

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
    public Task<IReadOnlyList<BandLeaders>> LeadersAsync(int[] bands, int perBand, string? preferredLang, CancellationToken ct) =>
        Task.Run<IReadOnlyList<BandLeaders>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (_engineRuntime.Runtime is not IExplorerReader reader)
                throw new IOException("Native leaderboard reader unavailable.");
            var claims = reader.BandLeaders(bands, perBand, preferredLang, null, ct);
            return ProjectLeaders(claims);
        }, ct);

    internal static IReadOnlyList<BandLeaders> ProjectLeaders(IEnumerable<NamedLeader> claims)
    {
        var groups = claims.GroupBy(r => new { r.Band, r.BandName }).OrderBy(g => g.Key.Band)
            .Select(g =>
            {
                var claimRows = g.Select(r => new ClaimLeaderRow(
                    r.ClaimId,
                    System.Text.Json.JsonSerializer.Deserialize<ClaimLeaderPart[]>(r.Parts)
                        ?? throw new InvalidDataException("Claim leaders returned no ordered constituents."),
                    r.Confidence,
                    r.Witnesses,
                    r.Trajectory)).ToArray();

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
        return groups;
    }

    /// <summary>
    /// The entity's edges counted by verdict class. epistemic_status assigns the classes
    /// and groups the counts server-side; nothing is re-derived from μ here.
    /// </summary>
    public Task<EntityRecordResponse?> EntityRecordAsync(string idHex, CancellationToken ct) =>
        TryParseIdHex(idHex) is { } id
            ? Task.Run<EntityRecordResponse?>(() => ReadSnapshot(v => Record(v, idHex.ToLowerInvariant(), id), ct), ct)
            : Task.FromResult<EntityRecordResponse?>(null);

    public Task<MatchupResponse?> MatchupAsync(string xRef, string yRef, CancellationToken ct) =>
        Task.Run(() => ReadSnapshot(view => Matchup(view, ResolvePair(view, [xRef, yRef])), ct), ct);

    internal static (byte[] Id, string Label)?[] ResolvePair(Snapshot view, string[] references)
    {
        var prepared = references.Select(value =>
        {
            if (ChessPositionRef.TryComposeId(value, out var position)) return (Id: position.ToBytes(), Text: (string?)null, Position: true);
            if (Hash128.TryParseHex(value, out var id)) return (Id: id.ToBytes(), Text: (string?)null, Position: false);
            return (Id: Hash128.Text(value).ToBytes(), Text: (string?)value, Position: false);
        }).ToArray();
        var rows = view.Read(EntitySection.ResolveRefs, prepared.Select(x => x.Id).ToArray(),
            static r => (Ordinal: r.GetInt64(0), Id: r.Id(1), Label: r.GetString(2), Present: r.GetBoolean(3)),
            terms: prepared.Select(x => x.Text).ToArray());
        if (rows.Length != references.Length) throw new InvalidDataException("Missing resolved reference.");
        var result = new (byte[] Id, string Label)?[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            if (rows[i].Ordinal != i + 1) throw new InvalidDataException("Invalid reference position.");
            if (prepared[i].Position) result[i] = (prepared[i].Id, Convert.ToHexStringLower(prepared[i].Id));
            else if (rows[i].Present) result[i] = (rows[i].Id, rows[i].Label);
        }
        return result;
    }

    internal static MatchupResponse? Matchup(Snapshot view, (byte[] Id, string Label)?[] pair, bool includeFacts = true)
    {
        if (pair[0] is not { } x || pair[1] is not { } y) return null;
        MatchupSide Side((byte[] Id, string Label) item)
        {
            string hex = Convert.ToHexStringLower(item.Id);
            return new MatchupSide(hex, item.Label, Record(view, hex, item.Id),
                includeFacts ? SalientFacts(view, item.Id, 6, false) : []);
        }
        var tape = view.Read(EntitySection.Contrast, [x.Id, y.Id], static r =>
            new TapeRow(r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetDecimal(3)), 60);
        return new MatchupResponse("matchup", Side(x), Side(y), tape);
    }

    public Task<ResponseFieldResponse?> ResponseFieldAsync(
        string xRef, string yRef, int? fanout, int nearest, CancellationToken ct)
        => ReadComparisonAsync(xRef, yRef, fanout, nearest, false, null, ct);

    public Task<ResponseFieldResponse?> ResponseFieldAsync(
        string xRef, string yRef, int? fanout, int nearest, string? preferredLang, CancellationToken ct)
        => ReadComparisonAsync(xRef, yRef, fanout, nearest, false, preferredLang, ct);

    public Task<ResponseFieldResponse?> LexiconAsync(string xRef, string? yRef, CancellationToken ct)
        => ReadComparisonAsync(xRef, yRef, 0, 0, true, null, ct);

    public Task<ResponseFieldResponse?> LexiconAsync(string xRef, string? yRef, string? preferredLang, CancellationToken ct)
        => ReadComparisonAsync(xRef, yRef, 0, 0, true, preferredLang, ct);

    public Task<ResponseFieldResponse?> LexiconAsync(string xRef, string? yRef, string? preferredLang, int rounds, CancellationToken ct)
        => ReadComparisonAsync(xRef, yRef, 0, 0, true, preferredLang, ct, rounds);

    private static readonly string[] DescriptiveRelations =
    [
        "definition", "definitions", "definition of the synset", "synset gloss",
        "skos:definition", "short definition", "gloss",
        "example", "examples", "example sentence"
    ];

    private Task<ResponseFieldResponse?> ReadComparisonAsync(
        string xRef, string? yRef, int? fanout, int nearest, bool lexical, string? preferredLang, CancellationToken ct, int rounds = 2) =>
        Task.Run(() => ReadSnapshot(view => Compare(view, ResolvePair(view, yRef is null ? [xRef] : [xRef, yRef]),
            fanout, nearest, lexical, preferredLang, rounds), ct), ct);

    internal static ResponseFieldResponse? Compare(Snapshot view, (byte[] Id, string Label)?[] roots,
        int? fanout, int nearest, bool lexical, string? language, int rounds)
    {
        if (roots.Any(root => root is null)) return null;
        return ReadFieldPage(view, roots.Select(root => root!.Value.Id).ToArray(),
            lexical ? null : fanout, lexical ? 0 : nearest, lexical, language, rounds, fanout ?? 0);
    }

    private static ResponseFieldResponse ReadLexiconEntry(Snapshot view, byte[] id,
        string? language, int fanout, int rounds) =>
        ReadFieldPage(view, [id], fanout, 0, true, language, rounds, fanout);

    private static ResponseFieldResponse ReadFieldPage(Snapshot view, byte[][] occurrences,
        int? keep, int nearest, bool lexical, string? language, int rounds, int fanout)
    {
        var page = view.Field(occurrences.Select(id => Hash128.FromBytes(id)).ToArray(), keep, rounds, nearest, language);
        IReadOnlyList<NpgsqlSubstrateReads.ResponseFieldRow> rows = Array.ConvertAll(page,
            row => new NpgsqlSubstrateReads.ResponseFieldRow(
                row.Round, row.Occurrence, row.Source, row.SourceLabel, row.Target, row.TargetLabel, row.Route,
                row.Claim, row.Relation, row.RelationLabel, row.Rating, row.Deviation, row.Volatility,
                row.Matches, row.Witnesses, row.Tier, row.Distance, row.Outbound, row.Origins, row.Targets,
                row.Bindings, row.Origins, true, row.Origins));
        var relationIds = rows.Where(row => row.Relation is not null).Select(row => row.Relation!)
            .DistinctBy(Convert.ToHexStringLower).ToArray();
        var relations = view.Read(EntitySection.LexiconRelations, relationIds, static r =>
            new NpgsqlSubstrateReads.LexiconRelationRow(r.Id(0), r.Text(1), r.GetBoolean(2), r.GetBoolean(3), r.GetBoolean(4)),
            terms: DescriptiveRelations);
        IReadOnlyList<NpgsqlSubstrateReads.LexicalReadingRow>? readings = null;
        HashSet<string>? unresolved = null;
        if (lexical)
        {
            readings = view.Read(EntitySection.LexiconReadings, occurrences, static r =>
                new NpgsqlSubstrateReads.LexicalReadingRow(r.GetInt32(0), r.GetInt32(1), r.Id(2), r.GetString(3),
                    r.Id(4), r.GetString(5), r.Id(6), r.GetString(7), r.Id(8), r.IsDBNull(9) ? null : r.Id(9),
                    r.GetDouble(10), r.GetDouble(11), r.GetInt64(12), r.GetInt64(13),
                    System.Text.Json.JsonSerializer.Deserialize<string[]>(r.GetString(14))),
                terms: DescriptiveRelations, language: language);
            (rows, unresolved) = DescribeLexiconReferences(view, rows, relations, readings, occurrences.Length == 1);
        }
        return ProjectLexiconField(rows, relations, lexical, fanout, nearest, occurrences.Length == 1, unresolved, occurrences, readings, rounds);
    }

    // A native reading has already been qualified by its relation and path.
    // A colon in the content can be punctuation in a dictionary gloss.
    private static bool HasReadingContent(NpgsqlSubstrateReads.LexicalReadingRow row)
        => row.Matches > 0 && row.TargetLabel.Length > 0
           && !row.TargetLabel.Equals(Convert.ToHexStringLower(row.Target), StringComparison.OrdinalIgnoreCase);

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

    private static (IReadOnlyList<NpgsqlSubstrateReads.ResponseFieldRow> Rows,HashSet<string> Unresolved) DescribeLexiconReferences(
        Snapshot view, IReadOnlyList<NpgsqlSubstrateReads.ResponseFieldRow> rows,
        IReadOnlyList<NpgsqlSubstrateReads.LexiconRelationRow> relations,
        IReadOnlyList<NpgsqlSubstrateReads.LexicalReadingRow>? directReadings,
        bool singleEntity)
    {
        var descriptive=relations.Where(row=>row.Descriptive).Select(row=>Convert.ToHexStringLower(row.Id)).ToHashSet();
        var labels=rows.Where(row=>row.Anchor is not null && row.Outbound==true && row.Textual && row.Matches>0 && row.Relation is not null
                && descriptive.Contains(Convert.ToHexStringLower(row.Relation)) && IsReadableLexiconValue(row.Label,row.Entity))
            .OrderBy(row=>row.Label.StartsWith('[') ? 1 : 0)
            .ThenByDescending(row=>row.Rating-row.Deviation*2)
            .DistinctBy(row=>Convert.ToHexStringLower(row.Anchor!))
            .ToDictionary(row=>Convert.ToHexStringLower(row.Anchor!),row=>row.Label);
        if (directReadings is not null)
        {
            foreach (var reading in directReadings
                .Where(r => HasReadingContent(r) && !r.RelationLabel.Contains("example", StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => r.TargetLabel.StartsWith('[') ? 1 : 0)
                .ThenByDescending(r => r.Rating - 2 * r.Deviation))
            {
                labels.TryAdd(Convert.ToHexStringLower(reading.Subject), reading.TargetLabel);
            }
        }
        var candidateRows = singleEntity
            ? rows
            : rows.Where(row => row.Route == 0 && row.Anchors.Any(side => row.Targets.Any(target => target != side))).ToArray();
        var references=candidateRows.SelectMany(row=>new[]{(Id:row.Entity,Label:(string?)row.Label),(Id:row.Anchor,Label:row.AnchorLabel)})
            .Where(item=>item.Id is not null && MayBeLexiconReference(item.Label,item.Id)
                && !labels.ContainsKey(Convert.ToHexStringLower(item.Id)))
            .Select(item=>item.Id!).DistinctBy(Convert.ToHexStringLower).ToArray();
        string[] names = ["label", "rdfs:label", "name"];
        string[] descriptionsCriteria = [.. names, "definition", "definitions", "definition of the synset",
            "synset gloss", "skos:definition", "short definition", "gloss"];
        var descriptions = view.Read(EntitySection.LexiconDescriptions, references, static r =>
            new NpgsqlSubstrateReads.LexiconDescriptionRow(r.Id(0), r.Text(1), r.GetBoolean(2)),
            names.Length, terms: descriptionsCriteria);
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
        bool lexical,int fanout,int nearest,bool singleEntity,HashSet<string>? unresolved=null,IReadOnlyList<byte[]>? roots=null,
        IReadOnlyList<NpgsqlSubstrateReads.LexicalReadingRow>? directReadings=null, int rounds=2)
    {
        var byRelation = relations.ToDictionary(row => Convert.ToHexStringLower(row.Id));
        static string? Hex(byte[]? id) => id is null ? null : Convert.ToHexStringLower(id);
        var rootIds = roots?.Select(id => Hex(id)!).ToHashSet();
        var compared = rows.Where(row => row.Route == 0 && row.Via is not null && row.Relation is not null && row.Matches>0
                && (byRelation[Hex(row.Relation)!].Canonical is not null || byRelation[Hex(row.Relation)!].Textual)
                && (singleEntity
                    ? row.Textual && !byRelation[Hex(row.Relation)!].Descriptive && IsReadableLexiconValue(row.Label,row.Entity)
                      && (byRelation[Hex(row.Relation)!].Canonical is not null || IsReadableLexiconValue(row.RelationLabel,row.Relation)) && row.Targets.Length == 0
                      && !(unresolved?.Contains(Hex(row.Entity)!)??false)
                      && !(unresolved?.Contains(Hex(row.Anchor)!)??false)
                    : row.Anchors.Any(side => row.Targets.Any(target => target != side)))).ToArray();
        // The native target origins include every other origin reaching the
        // same handle. Only a claim whose two endpoints are the two requested
        // identities directly relates them. Keep the other proofs separately.
        bool Direct(NpgsqlSubstrateReads.ResponseFieldRow row) => singleEntity ||
            (row.Anchor is not null && rootIds?.Contains(Hex(row.Anchor)!) == true &&
             rootIds.Contains(Hex(row.Entity)!) && !row.Anchor.AsSpan().SequenceEqual(row.Entity));
        var direct = compared.Where(Direct).ToArray();
        var comparedClaims = direct.SelectMany(row => row.BindingClaims).Select(id => Hex(id)!).ToHashSet();
        var comparedEntities = direct.SelectMany(row => new[] { Hex(row.Anchor),Hex(row.Entity) }).ToHashSet();

        var roles = (directReadings ?? []).Where(row => row.SubjectUpos is { Length: > 0 })
            .DistinctBy(row => Hex(row.Subject)).ToDictionary(row => Hex(row.Subject)!, row => row.SubjectUpos);
        var fieldReadings = rows.Where(row => row.Route == 0 && row.Outbound == true && row.Via is not null && row.Textual
                && row.Matches>0 && row.Relation is not null && row.Label != Hex(row.Entity) && row.Label.Any(char.IsLetter)
                && !(rootIds?.Contains(Hex(row.Entity)!) ?? false)
                && byRelation[Hex(row.Relation)!].Descriptive)
            .SelectMany(row =>
            {
                var claimIds = row.BindingClaims.Append(row.Via!).Select(id => Hex(id)!).Distinct().ToArray();
                var anchorHex = Hex(row.Anchor);
                bool bridged = (anchorHex is not null && comparedEntities.Contains(anchorHex))
                    || claimIds.Any(comparedClaims.Contains);
                double standing = row.Rating!.Value - 2 * row.Deviation!.Value;
                return row.ReadingOrigins.Select(side => (
                    Bridged: bridged,
                    Bracketed: row.Label.StartsWith('['),
                    Matches: row.Matches ?? 0,
                    Reading: new LexiconReading(side, row.Label, row.RelationLabel!, row.AnchorLabel!,
                        claimIds, row.Witnesses, standing, anchorHex,
                        TargetId: Hex(row.Entity), ClaimId: Hex(row.Via),
                        SubjectUpos: anchorHex is null ? null : roles.GetValueOrDefault(anchorHex))));
            });

        var resolvedReadings = (directReadings ?? Array.Empty<NpgsqlSubstrateReads.LexicalReadingRow>())
            .Where(row => HasReadingContent(row)
                && !(rootIds?.Contains(Hex(row.Target)!) ?? false))
            .Select(row =>
            {
                var claimIds = row.ViaClaim is not null
                    ? new[] { Hex(row.ViaClaim)!, Hex(row.Claim)! }.Distinct().ToArray()
                    : new[] { Hex(row.Claim)! };
                var anchorHex = Hex(row.Subject)!;
                bool bridged = comparedEntities.Contains(anchorHex) || claimIds.Any(comparedClaims.Contains);
                double standing = row.Rating - 2 * row.Deviation;
                return (
                    Bridged: bridged,
                    Bracketed: row.TargetLabel.StartsWith('['),
                    Matches: row.Matches,
                    Reading: new LexiconReading(row.Side, row.TargetLabel, row.RelationLabel, row.SubjectLabel,
                        claimIds, row.Witnesses, standing, anchorHex,
                        TargetId: Hex(row.Target), ClaimId: Hex(row.Claim), SubjectUpos: row.SubjectUpos));
            });

        var readings = fieldReadings.Concat(resolvedReadings)
            .OrderByDescending(item => item.Bridged)
            .ThenBy(item => item.Bracketed ? 1 : 0)
            .ThenByDescending(item => item.Reading.Standing)
            .ThenByDescending(item => item.Matches)
            .Select(item => item.Reading)
            // Equal renderings can be grounded by different claims or paths.
            .DistinctBy(row => (row.Side, row.ClaimId, string.Join(",", row.ClaimIds)))
            .ToArray();

        LexiconConnection[] Evidence(IEnumerable<NpgsqlSubstrateReads.ResponseFieldRow> evidence) => evidence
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
        return new(lexical ? "lexicon" : "response.field", rounds, fanout, nearest, rows.Select(row =>
        {
            if (row.Route == 0 && row.Via is null)
                throw new InvalidDataException("A Native relation response has no bound claim identity.");
            bool dualMember = row.Route == 0 && row.Anchor is not null && row.Relation is not null && row.Anchor.AsSpan().SequenceEqual(row.Relation);
            return new ResponseFieldEntry(row.Round, row.Occurrence, Hex(row.Anchor), row.AnchorLabel,
                Hex(row.Entity)!, row.Label,
                row.Route switch { 0 => "relation", 1 => "containment", 2 => "shape", _ => throw new InvalidDataException("Unknown Native coupling route.") },
                Hex(row.Via), dualMember ? null : Hex(row.Relation), dualMember ? "member" : row.RelationLabel, row.Rating, row.Deviation, row.Volatility,
                row.Matches, row.Witnesses, row.Distance, row.Outbound);
        }).ToArray(),readings,Evidence(direct),Evidence(compared.Where(row => !Direct(row))));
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
