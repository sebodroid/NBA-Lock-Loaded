namespace NbaTracker.Api.Models;

public record PropEstimate(
    int PropLineId,
    string MarketKey,
    string MarketLabel,
    string Category,          // "Passing" | "Rushing" | "Receiving" | "Defense" | "Other"
    decimal Line,
    int? OverOdds,
    int? UnderOdds,
    string Bookmaker,          // Over side's best-priced book
    string? UnderBookmaker,    // Under side's best-priced book — can differ from Bookmaker
    string OpponentAbbreviation,

    // Which season the history numbers below are drawn from: "current" once the player
    // has enough games this season, otherwise "prior" (last completed season) so there's
    // something to show early in the year. Rendered as a "Based on 2025" note.
    string StatBasis,

    // Player's own history against this stat, for the StatBasis season
    int GamesWithData,
    decimal? SeasonAverage,
    int HitCount,              // games where actual value exceeded the line
    decimal? HitRatePct,       // HitCount / GamesWithData, null if GamesWithData == 0

    // Opponent defensive context — null if not enough league data yet
    decimal? OpponentAllowedAverage,
    decimal? LeagueAllowedAverage,

    // Opponent's rank among all teams with data in this exact stat, 1 = allows the
    // fewest (toughest defense), TeamsRanked = allows the most (easiest matchup).
    // Derived from the same per-team allowed averages as OpponentAllowedAverage, just
    // ordered — gives "ranked 26th of 32" language instead of a bare average.
    int? OpponentDefensiveRank,
    int? TeamsRanked,

    // Player's hit rate against a line adjusted for this specific opponent's tendency
    // in this stat, relative to league average. Not a statistical probability — an
    // explainable heuristic: how often would he have cleared a bar shifted by the same
    // ratio his opponent's average allowed differs from the league average.
    decimal? EstimatedHitRatePct,

    // Raw count backing EstimatedHitRatePct (EstimatedHitRatePct = EstimatedHitCount /
    // GamesWithData) — exposed so callers ranking many props at once (HotBetsEndpoints)
    // can compute a sample-size-aware confidence bound instead of trusting the point
    // estimate alone. A 2-for-2 record and a 6-for-8 record can show the same-ish
    // percentage but aren't equally trustworthy.
    int? EstimatedHitCount,

    // Recent-form window (last 5 games played, regardless of statBasis) — a season-long
    // average can't see a role change, an injury return, or a defense's adjustment, so
    // this is shown alongside it rather than replacing it.
    int RecentGamesWithData,
    decimal? RecentHitRatePct,

    // Opportunity/usage signal (targets for receiving props, rush attempts for rushing
    // yardage/longest props) — null when not tracked for this market. See
    // PropMarketMapping for why this exists: a hit rate built on real volume is a more
    // repeatable edge than one built on an efficient outlier game.
    decimal? OpportunityAvg,
    string? OpportunityLabel
);

public record PlayerCardResponse(
    int PlayerId,
    string Name,
    string? TeamAbbreviation,
    int GamesPlayed,
    Dictionary<string, decimal> SeasonStats,
    List<PropEstimate> UpcomingProps,
    string? InjuryStatus,   // "Questionable" | "Doubtful" | "Out" | "Injured Reserve" | null (not listed)
    string? InjuryNote
);

// One player's prop line within the context of a specific game — the direct
// "what can I bet on tonight" view, reached from the game card rather than requiring
// the player to already appear in a leaderboard (which they won't, before their first
// game of a new season).
public record GamePropEntry(
    int PlayerId,
    string PlayerName,
    string? TeamAbbreviation,
    PropEstimate Estimate,
    string? InjuryStatus,
    string? InjuryNote
);

// One prop line surfaced on the "Hot Bets" list — same shape as GamePropEntry plus the
// game context, since a hot-bets list spans every upcoming game, not just one.
public record HotBetEntry(
    int PlayerId,
    string PlayerName,
    string? TeamAbbreviation,
    int GameId,
    string GameLabel,
    string GameDate,
    PropEstimate Estimate,

    // "Over" or "Under" — which direction this entry is recommending. Estimate's own
    // fields (HitCount, HitRatePct, etc.) always describe the Over side of the history;
    // for an Under entry, DisplayHitRatePct/DisplayHitCount below are the complement
    // (games that stayed under), which is what should actually be shown to the user.
    string Side,
    decimal DisplayHitRatePct,
    int DisplayHitCount,

    // The Wilson lower-bound confidence actually used to rank/qualify this entry, for
    // whichever side it is — exposed so downstream consumers (Parlays) don't have to
    // re-derive it and risk getting the Over/Under complement wrong.
    decimal ConfidencePct,

    // How our own past picks on this exact market + side have graded out — the app's
    // track record on this TYPE of bet, independent of this player's history.
    int TrackRecordHits,
    int TrackRecordGraded,

    // Where this prop opened (first price we recorded) and which way the market has moved
    // since, relative to THIS side: "with" = the line/price moved toward our side (money
    // came in on it), "against" = moved away (money on the other side), "none" = no
    // meaningful move, null = no price history for this prop yet.
    decimal? OpeningLine,
    int? OpeningOdds,
    string? LineMove,

    string? InjuryStatus,
    string? InjuryNote
);

// Confirmed: cleared the sample-size-aware confidence bound, the trustworthy pool used
// for grading/accuracy tracking and parlay legs. Developing: a strong point estimate but
// not enough games yet to clear that bound — shown separately rather than silently
// dropped, so "too early to tell" reads differently than "checked and it's not good."
public record HotBetsResponse(List<HotBetEntry> Confirmed, List<HotBetEntry> Developing);
