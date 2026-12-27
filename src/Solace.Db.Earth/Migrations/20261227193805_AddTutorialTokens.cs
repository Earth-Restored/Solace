using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Solace.Db.Earth.Migrations;

/// <inheritdoc />
#pragma warning disable MA0048 // File name must match type name
#pragma warning disable CA1707 // Identifiers should not contain underscores
public partial class _20261227193805_AddTutorialTokens : Migration
#pragma warning restore CA1707 // Identifiers should not contain underscores
#pragma warning restore MA0048 // File name must match type name
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Kind",
            table: "Tokens",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Lifetime",
            table: "Tokens",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Properties",
            table: "Tokens",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "TutorialCompleted",
            table: "Profiles",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "TutorialSeeded",
            table: "Profiles",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Kind",
            table: "Tokens");

        migrationBuilder.DropColumn(
            name: "Lifetime",
            table: "Tokens");

        migrationBuilder.DropColumn(
            name: "Properties",
            table: "Tokens");

        migrationBuilder.DropColumn(
            name: "TutorialCompleted",
            table: "Profiles");

        migrationBuilder.DropColumn(
            name: "TutorialSeeded",
            table: "Profiles");
    }
}
