using Microsoft.EntityFrameworkCore;
using NbaTracker.Api.Models;
using NbaTracker.Api.Services;
using NbaTracker.Data;
using NbaTracker.Data.Entities;

namespace NbaTracker.Api.Endpoints;

// The honest answer to "do the confidence numbers mean anything" — grades every
// PredictionSnapshot whose game has finaled against the real box score (never a stored
// status, same live-grading philosophy as BetEndpoints), then buckets by the confidence
// we originally gave it. If the 65-75% bucket isn't actually hitting somewhere around
// 65-75%, that's the thresholds lying, not bad luck, and it's exactly what this exists
// to catch. Hit rate alone can't say whether picks made money, so profit in units is
// reported alongside it, split by side and by market to show where the model has an edge.
public static class AccuracyEndpoints
{
    private static readonly (decimal Lo, decimal Hi, string Label)[] Buckets =
    [
        (65m, 75m, "65-75%"),
        (75m, 85m, "75-85%"),
        (85m, 95m, "85-95%"),
        (95m, 101m, "95-100%"),   // 101 so a 100% snapshot falls inside, not excluded at the edge
    ];

    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/", GetAccuracyAsync);
    }

    private sealed record GradedPick(string Side, string MarketKey, decimal ConfidencePct, bool Hit, int? Odds, string? LineMove);

    // GET /api/{sport}/accuracy
    private static async Task<IResult> GetAccuracyAsync(
        string sport, NbaTrackerDbContext db, CancellationToken ct)
    {
        if (!SportRoute.TryNormalize(sport, out sport))
            return Results.NotFound(new { error = $"Unknown sport: {sport}" });

        // Anytime TD is posted Yes-only, so an Under on it was never a bet anyone could
        // place — those snapshots came from a since-fixed bug and are left out entirely
        // rather than deleted, so they can't inflate the numbers.
        await PredictionGrader.GradePendingAsync(db, ct);

        var snapshots = await db.PredictionSnapshots
            .Where(p => p.Sport == sport
                     && !(p.Side == BetSide.Under && p.MarketKey == "player_anytime_td"))
            .ToListAsync(ct);

        int pending = snapshots.Count(s => s.Hit is null);

        // Closing line value: did the market move toward our pick after we made it? The
        // closing price is the last one recorded for the prop (props stop being posted at
        // kickoff). Beating the close consistently is the most reliable early sign that
        // picks have a real edge — it shows up long before win/loss stops being noise.
        var gameIds = snapshots.Select(s => s.GameId).Distinct().ToList();
        var lastSeen = db.PlayerPropLineHistories
            .Where(h => gameIds.Contains(h.GameId))
            .GroupBy(h => new { h.GameId, h.PlayerId, h.MarketKey })
            .Select(g => new { g.Key.GameId, g.Key.PlayerId, g.Key.MarketKey, RecordedAt = g.Max(h => h.RecordedAt) });
        var closers = (await db.PlayerPropLineHistories
                .Join(lastSeen,
                    h => new { h.GameId, h.PlayerId, h.MarketKey, h.RecordedAt },
                    l => new { l.GameId, l.PlayerId, l.MarketKey, l.RecordedAt },
                    (h, _) => new { h.GameId, h.PlayerId, h.MarketKey, h.Line, h.OverOdds, h.UnderOdds })
                .ToListAsync(ct))
            .GroupBy(c => (c.GameId, c.PlayerId, c.MarketKey))
            .ToDictionary(g => g.Key, g => g.First());

        int beatClose = 0, lostClose = 0, evenClose = 0;
        foreach (var s in snapshots.Where(s => s.Odds is not null && s.Hit is not null))
        {
            if (!closers.TryGetValue((s.GameId, s.PlayerId, s.MarketKey), out var close)) continue;
            bool isOver = s.Side == BetSide.Over;
            int? closeOdds = isOver ? close.OverOdds : close.UnderOdds;

            int verdict;   // +1 beat, -1 lost, 0 even
            if (close.Line != s.Line)
                verdict = (close.Line > s.Line) == isOver ? 1 : -1;
            else if (closeOdds is null)
                continue;
            else
            {
                var shift = ImpliedPct(closeOdds.Value) - ImpliedPct(s.Odds!.Value);
                verdict = shift >= 1m ? 1 : shift <= -1m ? -1 : 0;
            }

            if (verdict > 0) beatClose++;
            else if (verdict < 0) lostClose++;
            else evenClose++;
        }
        var graded = snapshots
            .Where(s => s.Hit is not null)
            .Select(s => new GradedPick(s.Side.ToString(), s.MarketKey, s.ConfidencePct, s.Hit!.Value, s.Odds, s.LineMove))
            .ToList();

        var bucketResponses = Buckets.Select(b =>
        {
            var inBucket = graded.Where(g => g.ConfidencePct >= b.Lo && g.ConfidencePct < b.Hi).ToList();
            int h = inBucket.Count(g => g.Hit);
            return new AccuracyBucket(b.Label, inBucket.Count, h, Pct(h, inBucket.Count));
        }).ToList();

        var overall = Slice("All", graded);

        var bySide = graded.GroupBy(g => g.Side)
            .Select(g => Slice(g.Key, g.ToList()))
            .OrderByDescending(s => s.Graded)
            .ToList();

        var byMarket = graded.GroupBy(g => g.MarketKey)
            .Select(g => Slice(PropMarketMapping.TryGetMapping(g.Key)?.Label ?? PropMarketMapping.PrettifyKey(g.Key), g.ToList()))
            .OrderByDescending(s => s.Graded)
            .ToList();

        // Only picks recorded since line movement started being tracked — older rows have
        // no movement data, and lumping them in with "no move" would blur the comparison.
        var byLineMove = graded.Where(g => g.LineMove is not null)
            .GroupBy(g => g.LineMove!)
            .Select(g => Slice(g.Key switch
            {
                "with" => "Market moved with us",
                "against" => "Market moved against us",
                _ => "No real move",
            }, g.ToList()))
            .OrderByDescending(s => s.Graded)
            .ToList();

        return Results.Ok(new AccuracyResponse(
            snapshots.Count, graded.Count, pending, overall.Hits, overall.HitRatePct,
            bucketResponses,
            overall.Priced, overall.Units, overall.RoiPct,
            bySide, byMarket, byLineMove,
            beatClose, lostClose, evenClose
        ));
    }

    private static AccuracySlice Slice(string label, List<GradedPick> picks)
    {
        int hits = picks.Count(p => p.Hit);
        var priced = picks.Where(p => p.Odds is not null).ToList();
        decimal units = priced.Sum(p => p.Hit ? WinUnits(p.Odds!.Value) : -1m);
        return new AccuracySlice(
            label, picks.Count, hits, Pct(hits, picks.Count),
            priced.Count, Math.Round(units, 2),
            priced.Count > 0 ? Math.Round(100m * units / priced.Count, 1) : null);
    }

    // Implied probability of American odds, in percent: -110 is 52.4, +150 is 40.
    private static decimal ImpliedPct(int americanOdds) => americanOdds < 0
        ? 100m * -americanOdds / (-americanOdds + 100m)
        : 100m * 100m / (americanOdds + 100m);

    // Profit on a 1-unit stake at American odds: +150 wins 1.5, -150 wins 0.667.
    private static decimal WinUnits(int americanOdds) =>
        americanOdds > 0 ? americanOdds / 100m : 100m / -americanOdds;

    private static decimal? Pct(int hits, int n) => n > 0 ? Math.Round(100m * hits / n, 1) : null;
}
