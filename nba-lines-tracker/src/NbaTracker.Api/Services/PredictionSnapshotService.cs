using NbaTracker.Api.Endpoints;
using NbaTracker.Data;

namespace NbaTracker.Api.Services;

// Records Hot Bets picks on a schedule rather than only when someone opens the page. The
// accuracy tracker is only as good as its sample, and five quiet weeks with no visitors
// produced zero new snapshots — data that can never be recovered after kickoff.
public class PredictionSnapshotService(
    IServiceScopeFactory scopes, ILogger<PredictionSnapshotService> log) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(3);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Let startup (migrations, first Worker sync) settle before the first pass.
        await Task.Delay(TimeSpan.FromMinutes(2), ct);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<NbaTrackerDbContext>();

                // Grade first so this pass's picks are filtered against an up-to-date track record.
                await PredictionGrader.GradePendingAsync(db, ct);
                var picks = await HotBetsEndpoints.GetRankedCandidatesAsync("nfl", db, ct);
                log.LogInformation("Prediction snapshot pass complete: {Count} confirmed picks", picks.Count);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Prediction snapshot pass failed");
            }

            await Task.Delay(Interval, ct);
        }
    }
}
