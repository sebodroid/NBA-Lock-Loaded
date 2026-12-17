using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NbaTracker.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPredictionSnapshotLineMove : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LineMove",
                table: "PredictionSnapshots",
                type: "text",
                nullable: true);

            // Backfill from line-movement history, mirroring HotBetsEndpoints' rule: compare
            // the prop's opening price (first history row) to its price when the snapshot was
            // taken. A line change decides it; otherwise a 2+ point implied-probability shift
            // in this side's price does. Snapshots with no history stay NULL (not recorded).
            migrationBuilder.Sql("""
                UPDATE "PredictionSnapshots" p SET "LineMove" = m.move
                FROM (
                    SELECT s."Id",
                        CASE
                            WHEN o."Line" <> c."Line" THEN
                                CASE WHEN (c."Line" > o."Line") = (s."Side" = 'Over') THEN 'with' ELSE 'against' END
                            WHEN o.side_odds IS NULL OR c.side_odds IS NULL THEN 'none'
                            WHEN (CASE WHEN c.side_odds < 0 THEN 100.0 * -c.side_odds / (-c.side_odds + 100) ELSE 10000.0 / (c.side_odds + 100) END)
                               - (CASE WHEN o.side_odds < 0 THEN 100.0 * -o.side_odds / (-o.side_odds + 100) ELSE 10000.0 / (o.side_odds + 100) END) >= 2 THEN 'with'
                            WHEN (CASE WHEN c.side_odds < 0 THEN 100.0 * -c.side_odds / (-c.side_odds + 100) ELSE 10000.0 / (c.side_odds + 100) END)
                               - (CASE WHEN o.side_odds < 0 THEN 100.0 * -o.side_odds / (-o.side_odds + 100) ELSE 10000.0 / (o.side_odds + 100) END) <= -2 THEN 'against'
                            ELSE 'none'
                        END AS move
                    FROM "PredictionSnapshots" s
                    CROSS JOIN LATERAL (
                        SELECT h."Line", CASE WHEN s."Side" = 'Over' THEN h."OverOdds" ELSE h."UnderOdds" END AS side_odds
                        FROM "PlayerPropLineHistories" h
                        WHERE h."GameId" = s."GameId" AND h."PlayerId" = s."PlayerId" AND h."MarketKey" = s."MarketKey"
                        ORDER BY h."RecordedAt" ASC LIMIT 1) o
                    CROSS JOIN LATERAL (
                        SELECT h."Line", CASE WHEN s."Side" = 'Over' THEN h."OverOdds" ELSE h."UnderOdds" END AS side_odds
                        FROM "PlayerPropLineHistories" h
                        WHERE h."GameId" = s."GameId" AND h."PlayerId" = s."PlayerId" AND h."MarketKey" = s."MarketKey"
                          AND h."RecordedAt" <= s."CreatedAt"
                        ORDER BY h."RecordedAt" DESC LIMIT 1) c
                ) m
                WHERE p."Id" = m."Id" AND p."LineMove" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LineMove",
                table: "PredictionSnapshots");
        }
    }
}
