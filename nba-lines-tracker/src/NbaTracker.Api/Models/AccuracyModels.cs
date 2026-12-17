namespace NbaTracker.Api.Models;

public record AccuracyBucket(
    string Range,          // e.g. "65-75%"
    int Graded,             // snapshots in this bucket whose game has gone final
    int Hits,
    decimal? HitRatePct     // null if Graded == 0 — nothing to show yet, not a 0%
);

// One slice of graded picks (a market, or a side) — hit rate alone can't say whether a
// slice made money, so profit is reported in units (1 unit risked per pick) over the
// picks whose price is known.
public record AccuracySlice(
    string Label,
    int Graded,
    int Hits,
    decimal? HitRatePct,
    int Priced,             // graded picks with a known price — the ROI denominator
    decimal Units,          // profit/loss risking 1 unit per priced pick
    decimal? RoiPct         // Units / Priced
);

public record AccuracyResponse(
    int TotalSnapshots,
    int GradedSnapshots,
    int PendingSnapshots,   // game hasn't gone final yet
    int OverallHits,
    decimal? OverallHitRatePct,
    List<AccuracyBucket> Buckets,
    int PricedSnapshots,
    decimal Units,
    decimal? RoiPct,
    List<AccuracySlice> BySide,
    List<AccuracySlice> ByMarket,
    List<AccuracySlice> ByLineMove,

    // Closing line value: picks whose line/price moved toward us by kickoff (beat), away
    // from us (lost), or didn't meaningfully move (even).
    int BeatClose,
    int LostClose,
    int EvenClose
);
