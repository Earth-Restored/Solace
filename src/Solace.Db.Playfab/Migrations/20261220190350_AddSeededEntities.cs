using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Solace.Db.Playfab.Migrations;

/// <inheritdoc />
#pragma warning disable MA0048 // File name must match type name
#pragma warning disable CA1707 // Identifiers should not contain underscores
public partial class _20261220190350_AddSeededEntities : Migration
#pragma warning restore CA1707 // Identifiers should not contain underscores
#pragma warning restore MA0048 // File name must match type name
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.CreateTable(
            name: "SeededEntities",
            columns: table => new
            {
                EntityType = table.Column<string>(type: "text", nullable: false),
                EntityKey = table.Column<string>(type: "text", nullable: false),
                ContentHash = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SeededEntities", x => new { x.EntityType, x.EntityKey });
            });

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropTable(
            name: "SeededEntities");
}
