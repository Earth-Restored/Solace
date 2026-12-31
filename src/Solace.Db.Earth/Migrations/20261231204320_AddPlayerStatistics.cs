using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Solace.Db.Earth.Migrations;

/// <inheritdoc />
#pragma warning disable MA0048 // File name must match type name
#pragma warning disable CA1707 // Identifiers should not contain underscores
public partial class _20261231204320_AddPlayerStatistics : Migration
#pragma warning restore CA1707 // Identifiers should not contain underscores
#pragma warning restore MA0048 // File name must match type name
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PlayerStatistics",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                BlocksPlaced = table.Column<long>(type: "bigint", nullable: false),
                BlocksCollected = table.Column<long>(type: "bigint", nullable: false),
                Deaths = table.Column<long>(type: "bigint", nullable: false),
                ItemsCrafted = table.Column<long>(type: "bigint", nullable: false),
                ItemsSmelted = table.Column<long>(type: "bigint", nullable: false),
                ToolsBroken = table.Column<long>(type: "bigint", nullable: false),
                MobsKilled = table.Column<long>(type: "bigint", nullable: false),
                BuildplateSeconds = table.Column<long>(type: "bigint", nullable: false),
                SharedBuildplateViews = table.Column<long>(type: "bigint", nullable: false),
                AdventuresPlayed = table.Column<long>(type: "bigint", nullable: false),
                TappablesCollected = table.Column<long>(type: "bigint", nullable: false),
                MobsCollected = table.Column<long>(type: "bigint", nullable: false),
                ChallengesCompleted = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlayerStatistics", x => x.Id);
                table.ForeignKey(
                    name: "FK_PlayerStatistics_Profiles_Id",
                    column: x => x.Id,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.Sql(
            """
            INSERT INTO "PlayerStatistics" (
                "Id",
                "BlocksPlaced",
                "BlocksCollected",
                "Deaths",
                "ItemsCrafted",
                "ItemsSmelted",
                "ToolsBroken",
                "MobsKilled",
                "BuildplateSeconds",
                "SharedBuildplateViews",
                "AdventuresPlayed",
                "TappablesCollected",
                "MobsCollected",
                "ChallengesCompleted"
            )
            SELECT
                "Id",
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0
            FROM "Profiles"
            ON CONFLICT ("Id") DO NOTHING;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropTable(
            name: "PlayerStatistics");
}
