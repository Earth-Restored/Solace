using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Solace.Db.Earth.Migrations;

/// <inheritdoc />
#pragma warning disable MA0048 // File name must match type name
#pragma warning disable CA1707 // Identifiers should not contain underscores
public partial class _20261214094341_AddMiniFigSlotsAndRecords : Migration
#pragma warning restore CA1707 // Identifiers should not contain underscores
#pragma warning restore MA0048 // File name must match type name
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ActiveMiniFigs",
            table: "Boosts",
            type: "text",
            nullable: false,
            defaultValue: "[null,null,null,null,null]");

        migrationBuilder.AddColumn<string>(
            name: "MiniFigRecords",
            table: "Boosts",
            type: "text",
            nullable: false,
            defaultValue: "{}");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ActiveMiniFigs",
            table: "Boosts");

        migrationBuilder.DropColumn(
            name: "MiniFigRecords",
            table: "Boosts");
    }
}
