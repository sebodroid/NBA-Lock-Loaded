using Microsoft.EntityFrameworkCore;
using NbaTracker.Api.Models;
using NbaTracker.Data;
using NbaTracker.Data.Entities;

namespace NbaTracker.Api.Endpoints;

public static class HotBetsEndpoints
{
    // How many days ahead of today to scan for candidate props — this week's slate,
    // not the whole season, since "hot bets" is meant as a short-term weekly pick list.
    private const int LookaheadDays = 7;

    // "Really high chance of hitting" per the user's own framing — a floor, not a target.
    // Fewer than `limit` qualifying props just means fewer results; the list is never
    // padded out with weaker bets to hit a round number.
    private const decimal MinHitRatePct = 65m;

    // A good season/opponent-adjusted number doesn't mean much if the player has gone
    // cold over their last few games — a role change, a nagging injury, or a defense
    // adjustment a season-long average can't see. Require at least this many recent
    // games before the recent-form check can veto a candidate at all (small samples are
    // too noisy to act on), then veto anything clearly diverging from its season signal.
    private const int MinRecentGamesForVeto = 3;
    private const decimal RecentFormVetoPct = 40m;

    // z=1.96 ~ 95% confidence — the standard choice, not tuned for this app specifically.
    private const double WilsonZ = 1.96;

    // Never recommend anything priced worse than -300: a "safe" -1000 pays almost nothing
    // and only looks useful stacked into a parlay. Internal so Parlays applies the same cap.
    internal const int MaxFavoriteOdds = -300;

    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/", GetHotBetsAsync);
    }

    // Wilson score interval lower bound: a conservative, sample-size-aware read on "how
    // often does this actually hit" instead of the raw hits/n percentage. A 2-for-2 record
    // scores far lower here than an 8-for-8 one even though both show 100% raw — the fewer
    // games observed, the more the true rate could plausibly be lower than what's been seen
    // so far, and this discounts for that automatically rather than needing a hand-picked
    // games-played cutoff. https://en.wikipedia.org/wiki/Binomial_proportion_confidence_interval
    private static decimal WilsonLowerBoundPct(int hits, int n) => WilsonBoundPct(hits, n, -1);
    private static decimal WilsonUpperBoundPct(int hits, int n) => WilsonBoundPct(hits, n, +1);

    private static decimal WilsonBoundPct(int hits, int n, int sign)
    {
        if (n <= 0) return sign < 0 ? 0m : 100m;
        double p = (double)hits / n;
        double z2 = WilsonZ * WilsonZ;
        double denominator = 1 + z2 / n;
        double center = p + z2 / (2 * n);
        double margin = WilsonZ * Math.Sqrt(p * (1 - p) / n + z2 / (4.0 * n * n));
        double bound = Math.Clamp((center + sign * margin) / denominator, 0, 1);
        return (decimal)(bound * 100);
    }

    // Hit rate a bet at these odds needs just to break even: -110 needs 52.4%, -200 needs 66.7%.
    private static decimal BreakEvenPct(int americanOdds) => americanOdds < 0
        ? 100m * -americanOdds / (-americanOdds + 100m)
        : 100m * 100m / (americanOdds + 100m);

    // The self-correcting part: once our own graded picks on a market + side are numerous
    // enough, a type of bet whose BEST plausible hit rate (Wilson upper bound) is still below
    // what this pick needs to break even has proven to lose money — not a cold streak, a
    // losing bet type — and stops being recommended. Using the upper bound keeps this
    // conservative: a merely unlucky stretch never shuts a market off.
    private const int MinTrackRecordPicks = 8;

    // Minimum implied-probability change (percentage points) for a price-only move to count.
    private const decimal MinPriceMovePct = 2m;

    // GET /api/{sport}/hot-bets?limit=10 — this week's best player-prop bets by estimated
    // hit rate, ranked across every upcoming game at once. Reuses the same per-prop
    // estimate PlayerEndpoints computes for a player card or a game's prop list — this
    // just scans all of them and surfaces the winners.
    private static async Task<IResult> GetHotBetsAsync(
        string sport, NbaTrackerDbContext db, CancellationToken ct, int limit = 10)
    {
        if (!SportRoute.TryNormalize(sport, out sport))
            return Results.NotFound(new { error = $"Unknown sport: {sport}" });

        limit = Math.Clamp(limit, 1, 25);

        var (confirmed, developing) = await GetCandidatePoolsAsync(sport, db, ct);
        return Results.Ok(new HotBetsResponse(
            confirmed.Take(limit).ToList(),
            developing.Take(limit).ToList()));
    }

    // Internal, not private — ParlayEndpoints reuses the exact same confirmed/vetted pool
    // of player props (same hit-rate floor, confidence bound, recent-form and opportunity
    // vetoes) as raw material for parlay legs, rather than re-deriving a separate, possibly
    // inconsistent notion of "a good prop bet." Parlays only ever see Confirmed — stacking
    // several small-sample Developing picks together would compound unreliable signals.
    internal static async Task<List<HotBetEntry>> GetRankedCandidatesAsync(
        string sport, NbaTrackerDbContext db, CancellationToken ct)
    {
        var (confirmed, _) = await GetCandidatePoolsAsync(sport, db, ct);
        return confirmed;
    }

    private static async Task<(List<HotBetEntry> Confirmed, List<HotBetEntry> Developing)> GetCandidatePoolsAsync(
        string sport, NbaTrackerDbContext db, CancellationToken ct)
    {
        var today = ApiClock.Today;
        var endDate = today.AddDays(LookaheadDays - 1);
        var statsStart = SeasonHelper.StatsStartDate(sport, today);

        var lines = await db.PlayerPropLines
            .Include(l => l.Player).ThenInclude(p => p.Team)
            .Include(l => l.Game).ThenInclude(g => g.HomeTeam)
            .Include(l => l.Game).ThenInclude(g => g.AwayTeam)
            .Where(l => l.Player.Sport == sport
                     && l.Game.GameDate >= today
                     && l.Game.GameDate <= endDate
                     && l.Game.Status != "FINAL"
                     && l.Game.Status != "POSTPONED")
            .ToListAsync(ct);

        var injuries = await InjuryLookup.GetForPlayersAsync(db, lines.Select(l => l.PlayerId), ct);

        // A player ruled Out (or on IR) shouldn't be "recommended" at all — Questionable/
        // Doubtful still show up, just tagged, since those players often do end up playing.
        static bool IsOut(string? status) => status is "Out" or "Injured Reserve";

        // Shared across every prop line below — this is the fix for Hot Bets being slow:
        // without these, BuildPropEstimateAsync independently re-queries the team table and
        // re-runs a league-wide aggregate query for every single prop line, even though a
        // whole week's slate has many lines sharing the same market (every game's
        // "Receiving Yards" prop asks the identical league-wide question). Computing each
        // market's league context once and reusing it here cuts what used to be dozens of
        // redundant full-league queries down to one per distinct market.
        var teamsById = await db.Teams.Where(t => t.Sport == sport).ToDictionaryAsync(t => t.Id, ct);
        var leagueCache = new Dictionary<string, PlayerEndpoints.LeagueAllowedContext>();
        var statsCache = new Dictionary<string, Dictionary<int, List<(DateOnly GameDate, decimal Value)>>>();

        var trackRecords = (await db.PredictionSnapshots
                .Where(p => p.Sport == sport && p.Hit != null)
                .GroupBy(p => new { p.MarketKey, p.Side })
                .Select(g => new { g.Key.MarketKey, g.Key.Side, Hits = g.Count(p => p.Hit == true), Graded = g.Count() })
                .ToListAsync(ct))
            .ToDictionary(r => (r.MarketKey, r.Side.ToString()), r => (r.Hits, r.Graded));

        // Opening price for every prop on this slate: the first history row per prop.
        var gameIds = lines.Select(l => l.GameId).Distinct().ToList();
        var firstSeen = db.PlayerPropLineHistories
            .Where(h => gameIds.Contains(h.GameId))
            .GroupBy(h => new { h.GameId, h.PlayerId, h.MarketKey })
            .Select(g => new { g.Key.GameId, g.Key.PlayerId, g.Key.MarketKey, RecordedAt = g.Min(h => h.RecordedAt) });
        var openers = (await db.PlayerPropLineHistories
                .Join(firstSeen,
                    h => new { h.GameId, h.PlayerId, h.MarketKey, h.RecordedAt },
                    f => new { f.GameId, f.PlayerId, f.MarketKey, f.RecordedAt },
                    (h, _) => new { h.GameId, h.PlayerId, h.MarketKey, h.Line, h.OverOdds, h.UnderOdds })
                .ToListAsync(ct))
            .GroupBy(o => (o.GameId, o.PlayerId, o.MarketKey))
            .ToDictionary(g => g.Key, g => g.First());

        var confirmed = new List<HotBetEntry>();
        var developing = new List<HotBetEntry>();
        foreach (var line in lines)
        {
            injuries.TryGetValue(line.PlayerId, out var injury);
            if (IsOut(injury.Status)) continue;

            var estimate = await PlayerEndpoints.BuildPropEstimateAsync(
                line.Player, line, statsStart, db, ct, teamsById, leagueCache, statsCache);
            if (estimate.GamesWithData < PlayerEndpoints.MinGamesForEstimate) continue;

            var overPct = estimate.EstimatedHitRatePct ?? estimate.HitRatePct;
            var overHits = estimate.EstimatedHitCount ?? estimate.HitCount;

            // Builds a candidate for one side, applying that side's own vetoes — returns
            // null if this line doesn't qualify on that side at all. Over and Under read
            // the SAME underlying history in opposite directions, so a veto that makes
            // sense for one is often backwards for the other, not just a mirror of it.
            HotBetEntry? BuildEntry(string side)
            {
                var isOver = side == "Over";

                // Only recommend a side a sportsbook actually offers — Anytime TD (and often
                // sacks) is posted "Yes"-only, so its Under has no price and can't be bet.
                var sideOdds = isOver ? estimate.OverOdds : estimate.UnderOdds;
                if (sideOdds is null) return null;
                if (sideOdds < MaxFavoriteOdds) return null;

                decimal? pct = isOver ? overPct : overPct is decimal op ? 100m - op : null;
                if (pct is null || pct < MinHitRatePct) return null;

                if (estimate.RecentGamesWithData >= MinRecentGamesForVeto
                    && estimate.RecentHitRatePct is decimal recentPct)
                {
                    // Over: vetoed by going cold (recent rate too low). Under: vetoed by
                    // going hot (recent rate too high) — the same signal read backwards.
                    if (isOver && recentPct < RecentFormVetoPct) return null;
                    if (!isOver && recentPct > 100m - RecentFormVetoPct) return null;
                }

                // Opportunity veto only applies to Over — "low volume undermines a
                // repeatable edge" doesn't invert cleanly into "low volume supports an
                // Under" without real calibration against graded Under outcomes, which
                // doesn't exist yet. No veto is applied here rather than guessing one.
                if (isOver)
                {
                    var opportunityFloor = PropMarketMapping.TryGetMapping(line.MarketKey)?.OpportunityMinAvg;
                    if (opportunityFloor is not null
                        && estimate.OpportunityAvg is not null
                        && estimate.OpportunityAvg < opportunityFloor) return null;
                }

                trackRecords.TryGetValue((line.MarketKey, side), out var record);
                if (record.Graded >= MinTrackRecordPicks
                    && WilsonUpperBoundPct(record.Hits, record.Graded) < BreakEvenPct(sideOdds.Value))
                    return null;

                // Market movement since open, read relative to this side. A line change is
                // the stronger signal (Over 3.5 -> 4.5 means books are taking Over money);
                // with the line unchanged, the price itself moving 2+ points of implied
                // probability counts — smaller wiggles are mostly the best-price book
                // changing between syncs, not real money.
                openers.TryGetValue((line.GameId, line.PlayerId, line.MarketKey), out var opener);
                var openingOdds = opener is null ? null : isOver ? opener.OverOdds : opener.UnderOdds;
                string? lineMove = opener is null ? null : "none";
                if (opener is not null && opener.Line != line.Line)
                {
                    bool lineUp = line.Line > opener.Line;
                    lineMove = isOver == lineUp ? "with" : "against";
                }
                else if (openingOdds is int oo)
                {
                    var shift = BreakEvenPct(sideOdds.Value) - BreakEvenPct(oo);
                    if (Math.Abs(shift) >= MinPriceMovePct) lineMove = shift > 0 ? "with" : "against";
                }

                var hits = isOver ? overHits : estimate.GamesWithData - overHits;
                var confidence = WilsonLowerBoundPct(hits, estimate.GamesWithData);

                return new HotBetEntry(
                    line.Player.Id,
                    line.Player.Name,
                    line.Player.Team?.Abbreviation,
                    line.Game.Id,
                    $"{line.Game.AwayTeam.Abbreviation} @ {line.Game.HomeTeam.Abbreviation}",
                    line.Game.GameDate.ToString("yyyy-MM-dd"),
                    estimate,
                    side,
                    pct.Value,
                    hits,
                    confidence,
                    record.Hits,
                    record.Graded,
                    opener?.Line,
                    openingOdds,
                    lineMove,
                    injury.Status,
                    injury.Note
                );
            }

            // Confidence, not the raw point estimate, decides which bucket a side lands
            // in — a 2-for-2 record and a 6-for-8 record can show a similar or even
            // identical percentage, but they aren't equally trustworthy. A pick that
            // clears the point-estimate floor but not this bound still has real signal
            // worth surfacing — it just goes to Developing, not dropped.
            foreach (var side in new[] { "Over", "Under" })
            {
                var entry = BuildEntry(side);
                if (entry is null) continue;
                (entry.ConfidencePct >= MinHitRatePct ? confirmed : developing).Add(entry);
            }
        }

        // Accuracy tracking only grades Confirmed picks — Developing is a UI-only surface
        // for "worth watching," not a prediction the system is standing behind yet.
        await SnapshotNewCandidatesAsync(sport, confirmed, db, ct);

        List<HotBetEntry> RankedBy(List<HotBetEntry> list) => list
            .OrderByDescending(c => c.ConfidencePct)
            .ThenByDescending(c => c.Estimate.GamesWithData)
            .ToList();

        return (RankedBy(confirmed), RankedBy(developing));
    }

    // Records the FIRST time each (Game, Player, Market) ever qualified as a Hot Bet —
    // see PredictionSnapshot for why this matters. Idempotent: the unique index means a
    // candidate that already has a snapshot from an earlier request this week is simply
    // left alone, never overwritten with a later (possibly different) confidence number.
    // Every qualifying candidate gets snapshotted here, not just the top N a caller ends
    // up showing — the accuracy tracker should see the whole qualifying pool, not an
    // arbitrarily limited slice of it.
    private static async Task SnapshotNewCandidatesAsync(
        string sport, List<HotBetEntry> candidates, NbaTrackerDbContext db, CancellationToken ct)
    {
        if (candidates.Count == 0) return;

        var gameIds = candidates.Select(c => c.GameId).Distinct().ToList();
        var existingKeys = await db.PredictionSnapshots
            .Where(p => gameIds.Contains(p.GameId))
            .Select(p => new { p.GameId, p.PlayerId, p.MarketKey, p.Side })
            .ToListAsync(ct);
        var existing = existingKeys.Select(k => (k.GameId, k.PlayerId, k.MarketKey, k.Side)).ToHashSet();

        foreach (var c in candidates)
        {
            var side = Enum.Parse<BetSide>(c.Side);
            var key = (c.GameId, c.PlayerId, c.Estimate.MarketKey, side);
            if (existing.Contains(key)) continue;

            db.PredictionSnapshots.Add(new PredictionSnapshot
            {
                Sport = sport,
                GameId = c.GameId,
                PlayerId = c.PlayerId,
                MarketKey = c.Estimate.MarketKey,
                Side = side,
                Line = c.Estimate.Line,
                ConfidencePct = c.DisplayHitRatePct,
                Odds = side == BetSide.Over ? c.Estimate.OverOdds : c.Estimate.UnderOdds,
                LineMove = c.LineMove,
                CreatedAt = DateTime.UtcNow
            });
            existing.Add(key);   // guards against duplicate candidates within this same batch
        }

        await db.SaveChangesAsync(ct);
    }
}
