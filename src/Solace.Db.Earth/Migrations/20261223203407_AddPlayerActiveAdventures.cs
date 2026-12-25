using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Solace.Db.Earth.Migrations;

/// <inheritdoc />
#pragma warning disable MA0048 // File name must match type name
#pragma warning disable CA1707 // Identifiers should not contain underscores
public partial class _20261223203407_AddPlayerActiveAdventures : Migration
#pragma warning restore CA1707 // Identifiers should not contain underscores
#pragma warning restore MA0048 // File name must match type name
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PlayerActiveAdventures",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                AdventureBuildplateId = table.Column<Guid>(type: "uuid", nullable: false),
                CrystalItemId = table.Column<Guid>(type: "uuid", nullable: false),
                Rarity = table.Column<int>(type: "integer", nullable: false),
                Lat = table.Column<double>(type: "double precision", nullable: false),
                Lon = table.Column<double>(type: "double precision", nullable: false),
                TileId = table.Column<string>(type: "text", nullable: false),
                SpawnTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ExpirationTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                IsDirty = table.Column<bool>(type: "boolean", nullable: false),
                ChestOpened = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlayerActiveAdventures", x => x.Id);
                table.ForeignKey(
                    name: "FK_PlayerActiveAdventures_Profiles_ProfileId",
                    column: x => x.ProfileId,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PlayerActiveAdventures_ProfileId_ExpirationTime",
            table: "PlayerActiveAdventures",
            columns: ["ProfileId", "ExpirationTime"]);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropTable(
            name: "PlayerActiveAdventures");
}
