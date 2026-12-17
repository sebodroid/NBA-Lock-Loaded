using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NbaTracker.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPredictionSnapshotOdds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Odds",
                table: "PredictionSnapshots",
                type: "integer",
                nullable: true);

            // Backfill the price each existing snapshot was made at from line-movement
            // history: the most recent recorded price at or before the snapshot. Only fills
            // the new (all-NULL) column, so nothing existing is overwritten.
            migrationBuilder.Sql("""
                UPDATE "PredictionSnapshots" p SET "Odds" = (
                    SELECT CASE WHEN p."Side" = 'Over' THEN h."OverOdds" ELSE h."UnderOdds" END
                    FROM "PlayerPropLineHistories" h
                    WHERE h."GameId" = p."GameId" AND h."PlayerId" = p."PlayerId"
                      AND h."MarketKey" = p."MarketKey" AND h."RecordedAt" <= p."CreatedAt"
                    ORDER BY h."RecordedAt" DESC
                    LIMIT 1)
                WHERE p."Odds" IS NULL;
                """);

            // Anything history didn't cover falls back to the last stored line for that prop.
            migrationBuilder.Sql("""
                UPDATE "PredictionSnapshots" p SET "Odds" = (
                    SELECT CASE WHEN p."Side" = 'Over' THEN l."OverOdds" ELSE l."UnderOdds" END
                    FROM "PlayerPropLines" l
                    WHERE l."GameId" = p."GameId" AND l."PlayerId" = p."PlayerId"
                      AND l."MarketKey" = p."MarketKey")
                WHERE p."Odds" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Odds",
                table: "PredictionSnapshots");
        }
    }
}
