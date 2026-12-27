namespace Laplace.Chess.Service;

/// <summary>
/// FIDE acquisition for the operator Lab. Discovery comes from FIDE's published
/// rating estate enriched with verified FIDE &lt;-&gt; Chess.com/Lichess crosswalk links
/// (<see cref="ChessFideLinkStore"/>). Selecting a profile or enabling cohort ingest
/// acquires and witnesses real online games and identity links rather than no-oping.
/// </summary>
internal static class FideLabRunners
{
    public static async Task RunSearchAsync(
        ChessLabService lab, ChessLabService.JobSlot slot, CancellationToken ct)
    {
        string query = Config(slot.Job.Config, "query", "").Trim();
        if (query.Length < 2)
            throw new ArgumentException("FIDE search needs at least two characters.", nameof(query));

        int limit = ChessLabRunners.ParseInt(slot.Job.Config, "limit", 25, 1, int.MaxValue);
        IReadOnlyList<FidePlayerCandidate> candidates;
        if (query.Length is >= 4 and <= 12 && query.All(char.IsDigit))
        {
            candidates = [await FideRatingList.FindByIdAsync(query, ct)];
        }
        else
        {
            candidates = await FideRatingList.SearchAsync(query, limit, ct);
        }

        var links = await ChessFideLinkStore.ReadAllByFideIdAsync(ct: ct);
        int linked = candidates.Count(c => links.TryGetValue(c.FideId, out var entry) && entry.Accounts.Any(a => !a.Conflict));
        lab.Publish(slot, FideTable($"FIDE matches for {query} · up to {limit}", candidates, links, actionable: true));
        lab.Publish(slot, new ChessLabMetricEvent("matches", candidates.Count));
        lab.Publish(slot, new ChessLabMetricEvent("linked_players", linked));
        lab.UpdateSummary(slot, new ChessLabJobSummary(
            candidates.Count, candidates.Count,
            query.All(char.IsDigit)
                ? $"{candidates.Count} exact official FIDE identity ({linked} linked)"
                : $"{candidates.Count} official FIDE candidates ({linked} linked to Chess.com/Lichess)"));
    }

    internal static (string Population, int? Limit, bool EveryAccount) RosterScope(IReadOnlyDictionary<string,string> config)
    {
        string population = Config(config, "population", "ranked");
        if (population is not ("ranked" or "linked" or "all-linked"))
            throw new ArgumentException("Choose ranked, linked or all-linked players.");
        int? limit = population == "all-linked" ? null : ChessLabRunners.ParseInt(config, "limit", 25, 1, int.MaxValue);
        return (population, limit, ChessLabRunners.ParseBool(config, "everyAccount", false));
    }

    internal static IReadOnlyList<ChessLinkedAccount> EligibleAccounts(
        IReadOnlyDictionary<string, ChessFideLinkEntry> links, string id, string site, bool everyAccount)
    {
        if (!links.TryGetValue(id, out var link)) return [];
        if (everyAccount)
            return link.Accounts.Where(a => !a.Conflict && (site == "auto" || a.Site == site)).ToArray();
        return TryResolveHandle(links, id, site, out var provider, out var handle)
            ? link.Accounts.Where(a => !a.Conflict && a.Site == provider &&
                string.Equals(a.User, handle, StringComparison.OrdinalIgnoreCase)).ToArray()
            : [];
    }

    public static async Task RunRosterAsync(
        ChessLabService lab, ChessLabService.JobSlot slot, CancellationToken ct)
    {
        string cohort = Config(slot.Job.Config, "cohort", "open").Trim().ToLowerInvariant();
        var (population, limit, everyAccount) = RosterScope(slot.Job.Config);
        bool ingest = ChessLabRunners.ParseBool(slot.Job.Config, "ingest", false);
        string site = NormalizeSitePreference(Config(slot.Job.Config, "site", "auto"));
        int? maxPerPlayer = ChessGameFetcher.ResolveArchiveLimit(ChessLabRunners.ParseBool(slot.Job.Config, "all", false),
            Config(slot.Job.Config, "maxPerPlayer", "200"));
        if (!ChessGameFetcher.FideCohorts.Contains(cohort))
            throw new ArgumentException($"unknown FIDE cohort '{cohort}'", nameof(cohort));

        var links = await ChessFideLinkStore.ReadAllByFideIdAsync(ct: ct);
        var eligible = links.Keys.ToDictionary(id => id, id => EligibleAccounts(links, id, site, everyAccount), StringComparer.Ordinal);
        HashSet<string>? linked = population == "ranked" ? null :
            eligible.Where(kv => kv.Value.Count > 0).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
        var candidates = await FideRatingList.TopAsync(cohort, limit, ct, linked);
        var targets = new List<(FidePlayerCandidate Candidate, string Provider, string Handle)>();
        int excluded = 0;
        foreach (var c in candidates)
        {
            if (!eligible.TryGetValue(c.FideId, out var accounts) || accounts.Count == 0) { excluded++; continue; }
            foreach (var account in accounts)
                targets.Add((c, account.Site, account.User));
        }

        string selection = population switch {
            "ranked" => $"Top {limit} ranked",
            "linked" => $"Top {limit} with eligible links",
            _ => "All ranked players with eligible links"
        };
        lab.Publish(slot, FideTable($"FIDE {cohort} · {selection} · {targets.Count} eligible accounts",
            candidates, links, actionable: true, site, maxPerPlayer));
        lab.Publish(slot, new ChessLabMetricEvent("linked_accounts", targets.Count));

        if (!ingest)
        {
            lab.UpdateSummary(slot, new ChessLabJobSummary(
                candidates.Count, candidates.Count,
                $"{candidates.Count} FIDE {cohort} profiles · {targets.Count} selected accounts · {excluded} profiles without an eligible account"));
            return;
        }

        if (targets.Count == 0)
        {
            throw new InvalidOperationException(
                $"No eligible {site} account for this FIDE {cohort} selection. Check links and provider filters.");
        }

        int seeded = 0;
        int failed = 0;
        long totalGames = 0;
        for (int i = 0; i < targets.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (cand, provider, handle) = targets[i];
            lab.Publish(slot, new ChessLabLogEvent("info",
                $"[{i + 1}/{targets.Count}] Seeding FIDE {cand.FideId} ({cand.Name}) via {provider}:{handle} ({maxPerPlayer?.ToString() ?? "all"} games)"));
            try
            {
                var res = await ChessLabRunners.AcquirePlayerGamesCoreAsync(
                    lab, slot, handle, provider, cand.FideId, maxPerPlayer,
                    ingest: true, persistPgn: false, publishTables: false, ct, linkedOnly: true);
                seeded++;
                totalGames += res.GamesFetched;
                lab.Publish(slot, new ChessLabMetricEvent("accounts_processed", seeded));
                lab.Publish(slot, new ChessLabMetricEvent("games_fetched", totalGames));
                lab.UpdateSummary(slot, new ChessLabJobSummary(
                    i + 1, targets.Count,
                    $"Processed {seeded}/{targets.Count} FIDE {cohort} accounts · {totalGames} games fetched · new game count unavailable"));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                lab.Publish(slot, new ChessLabLogEvent("warn",
                    $"Skipped FIDE {cand.FideId} ({cand.Name}, {provider}:{handle}): {ex.Message}"));
            }
        }

        if (seeded == 0)
            throw new InvalidOperationException(
                $"Cohort seed failed for all {targets.Count} FIDE {cohort} accounts ({failed} errors).");

        lab.UpdateSummary(slot, new ChessLabJobSummary(
            targets.Count, targets.Count,
            $"Processed {seeded}/{targets.Count} FIDE {cohort} accounts · {totalGames} games fetched · new game count unavailable ({excluded} profiles without an eligible account, {failed} errors)"));
    }

    public static async Task RunProfileAsync(
        ChessLabService lab, ChessLabService.JobSlot slot, CancellationToken ct)
    {
        string fideId = Config(slot.Job.Config, "fideId", "").Trim();
        bool ingest = ChessLabRunners.ParseBool(slot.Job.Config, "ingest", true);
        bool all = ChessLabRunners.ParseBool(slot.Job.Config, "all", false);
        string site = NormalizeSitePreference(Config(slot.Job.Config, "site", "auto"));
        int? max = ChessGameFetcher.ResolveArchiveLimit(all, Config(slot.Job.Config, "max", "500"));

        var candidate = await FideRatingList.FindByIdAsync(fideId, ct);
        var links = await ChessFideLinkStore.ReadAllByFideIdAsync(ct: ct);
        links.TryGetValue(candidate.FideId, out var link);
        var profile = Profile(candidate, cohort: null);
        lab.Publish(slot, ProfileTable(profile, link));

        if (!ingest)
        {
            lab.UpdateSummary(slot, new ChessLabJobSummary(
                1, 1,
                link is not null
                    ? $"{profile.DisplayName} (Chess.com: {link.ChessCom ?? "—"}, Lichess: {link.Lichess ?? "—"})"
                    : $"{profile.DisplayName} read from FIDE (no linked online handle)"));
            return;
        }

        if (!TryResolveHandle(links, candidate.FideId, site, out var provider, out var handle))
        {
            throw new InvalidOperationException(
                $"FIDE {candidate.FideId} ({candidate.Name}) has no linked {(site == "auto" ? "Chess.com or Lichess" : site)} handle in $LAPLACE_DATA/Games/Chess/fide/links. Link one on their player page or refresh the Wikidata chess cartridge.");
        }

        lab.Publish(slot, new ChessLabLogEvent("info",
            $"Resolved FIDE {candidate.FideId} ({candidate.Name}) -> {provider}:{handle}; acquiring games (cap={(max is null ? "all" : max.Value.ToString())})"));
        var res = await ChessLabRunners.AcquirePlayerGamesCoreAsync(
            lab, slot, handle, provider, candidate.FideId, max,
            ingest: true, persistPgn: false, publishTables: true, ct, linkedOnly: true);
        lab.Publish(slot, new ChessLabMetricEvent("games_fetched", res.GamesFetched));
        lab.Publish(slot, new ChessLabMetricEvent("pgn_files_processed", 1));
        if (res.Linked)
            lab.Publish(slot, new ChessLabMetricEvent("identity_linked", 1));
        string witness = res.Provider == "chesscom" ? "Chess.com" : "Lichess";
        lab.UpdateSummary(slot, new ChessLabJobSummary(
            res.GamesFetched, res.GamesFetched,
            $"{profile.DisplayName} ({res.Provider}:{res.Handle}) · {res.GamesFetched} {witness} games fetched · PGN processed · new game count unavailable"));
    }

    internal static ChessPlayerProfile Profile(FidePlayerCandidate candidate, string? cohort)
    {
        var ratings = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (candidate.Standard > 0) ratings["standard"] = candidate.Standard;
        if (candidate.Rapid > 0) ratings["rapid"] = candidate.Rapid;
        if (candidate.Blitz > 0) ratings["blitz"] = candidate.Blitz;
        var facts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (candidate.BirthYear > 0) facts["birth_year"] = candidate.BirthYear.ToString();
        if (!string.IsNullOrWhiteSpace(cohort)) facts["cohort"] = cohort;
        if (candidate.Rank is { } rank) facts["rank"] = rank.ToString();
        return new ChessPlayerProfile(
            "fide", candidate.FideId, candidate.Name, candidate.Name, null,
            candidate.Title, candidate.Federation, candidate.FideId, null,
            [candidate.Name], [$"https://ratings.fide.com/profile/{candidate.FideId}"],
            ratings, facts);
    }

    private static string NormalizeSitePreference(string raw)
    {
        string s = (raw ?? "auto").Trim().ToLowerInvariant();
        if (s is "" or "auto" or "any") return "auto";
        if (s is "chess.com" or "chess" or "chesscom") return "chesscom";
        if (s == "lichess") return "lichess";
        throw new ArgumentException($"unknown site preference '{raw}' (expected auto, chesscom, or lichess).", nameof(raw));
    }

    private static bool TryResolveHandle(
        IReadOnlyDictionary<string, ChessFideLinkEntry> links,
        string fideId,
        string sitePref,
        out string provider,
        out string handle)
    {
        provider = "";
        handle = "";
        if (!links.TryGetValue(fideId, out var entry))
            return false;
        if (sitePref == "chesscom")
        {
            if (string.IsNullOrWhiteSpace(entry.ChessCom)) return false;
            provider = "chesscom";
            handle = entry.ChessCom;
            return true;
        }
        if (sitePref == "lichess")
        {
            if (string.IsNullOrWhiteSpace(entry.Lichess)) return false;
            provider = "lichess";
            handle = entry.Lichess;
            return true;
        }
        if (!string.IsNullOrWhiteSpace(entry.ChessCom))
        {
            provider = "chesscom";
            handle = entry.ChessCom;
            return true;
        }
        if (!string.IsNullOrWhiteSpace(entry.Lichess))
        {
            provider = "lichess";
            handle = entry.Lichess;
            return true;
        }
        return false;
    }

    private static ChessLabTableEvent ProfileTable(ChessPlayerProfile profile, ChessFideLinkEntry? link)
        => new("Official FIDE profile",
            ["FIDE ID", "Name", "Title", "Federation", "Ratings", "Chess.com", "Lichess"],
            [[profile.ProviderId, profile.DisplayName, profile.Title ?? "", profile.Federation ?? "",
              string.Join(", ", profile.Ratings.Select(static x => $"{x.Key} {x.Value}")),
              link?.ChessCom ?? "", link?.Lichess ?? ""]]);

    private static ChessLabTableEvent FideTable(
        string title,
        IReadOnlyList<FidePlayerCandidate> candidates,
        IReadOnlyDictionary<string, ChessFideLinkEntry> links,
        bool actionable, string preferredSite = "auto", int? gamesPerPlayer = null)
        => new(title,
            ["Rank", "FIDE ID", "Name", "Title", "Fed", "Standard", "Rapid", "Blitz", "Born", "Chess.com", "Lichess"],
            candidates.Select(c =>
            {
                links.TryGetValue(c.FideId, out var link);
                return (IReadOnlyList<string>)[
                    c.Rank?.ToString() ?? "", c.FideId, c.Name, c.Title ?? "", c.Federation,
                    c.Standard == 0 ? "" : c.Standard.ToString(),
                    c.Rapid == 0 ? "" : c.Rapid.ToString(),
                    c.Blitz == 0 ? "" : c.Blitz.ToString(),
                    c.BirthYear == 0 ? "" : c.BirthYear.ToString(),
                    link?.ChessCom ?? "",
                    link?.Lichess ?? "",
                ];
            }).ToArray(),
            actionable ? new ChessLabTableAction("Import games", "player-games-fetch", "fideId", 1,
                candidates.Select(c => c.FideId).Distinct(StringComparer.Ordinal).ToDictionary(id => id,
                    id => (IReadOnlyList<ChessLinkedAccount>)(links.TryGetValue(id, out var link) ? link.Accounts : []),
                    StringComparer.Ordinal), preferredSite, gamesPerPlayer) : null);

    private static string Config(IReadOnlyDictionary<string, string> cfg, string key, string fallback)
        => cfg.TryGetValue(key, out var value) ? value : fallback;
}
