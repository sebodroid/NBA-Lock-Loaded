using Microsoft.EntityFrameworkCore;
using NbaTracker.Data;
using NbaTracker.Data.Entities;

namespace NbaTracker.Api.Services;

public static class PredictionGrader
{
    // Grades every snapshot whose game has gone final but hasn't been graded yet, and stores
    // the result. A final game's box score doesn't change, so each pick is graded exactly
    // once instead of re-resolved on every Accuracy page load and every Hot Bets pass.
    public static async Task GradePendingAsync(NbaTrackerDbContext db, CancellationToken ct)
    {
        var pending = await db.PredictionSnapshots
            .Where(p => p.Hit == null && p.Game.Status == "FINAL")
            .ToListAsync(ct);
        if (pending.Count == 0) return;

        foreach (var snap in pending)
        {
            var actual = await PropStatResolver.GetGameValueAsync(db, snap.PlayerId, snap.GameId, snap.MarketKey, ct);
            if (actual is null) continue;   // stat not synced yet — try again next pass

            bool over = actual > snap.Line;
            snap.Hit = snap.Side == BetSide.Over ? over : !over;
        }

        await db.SaveChangesAsync(ct);
    }
}
