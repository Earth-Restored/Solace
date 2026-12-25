using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Solace.Db.Earth.Migrations;

/// <inheritdoc />
#pragma warning disable MA0048 // File name must match type name
#pragma warning disable CA1707 // Identifiers should not contain underscores
public partial class _20261225193653_AddTemplateBuildplateType : Migration
#pragma warning restore CA1707 // Identifiers should not contain underscores
#pragma warning restore MA0048 // File name must match type name
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Type",
            table: "TemplateBuildplates",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.Sql(
            """
            UPDATE "TemplateBuildplates"
            SET "Type" = 1, "Name" = SUBSTR("Name", 9)
            WHERE "Name" LIKE '[STORE] %';
            """);

        migrationBuilder.Sql(
            """
            UPDATE "TemplateBuildplates"
            SET "Type" = 2, "Name" = SUBSTR("Name", 9)
            WHERE "Name" LIKE '[LEVEL] %';
            """);

        migrationBuilder.Sql(
            """
            UPDATE "TemplateBuildplates"
            SET "Type" = 2
            WHERE "Type" = 0 AND "RequiredLevel" IS NOT NULL;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropColumn(
            name: "Type",
            table: "TemplateBuildplates");
}
