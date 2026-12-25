using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Solace.Db.Earth.Migrations;

/// <inheritdoc />
#pragma warning disable MA0048 // File name must match type name
#pragma warning disable CA1707 // Identifiers should not contain underscores
public partial class _20261223195931_AddEncounterBuildplateAdventureFields : Migration
#pragma warning restore CA1707 // Identifiers should not contain underscores
#pragma warning restore MA0048 // File name must match type name
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "AdventureLogicJson",
            table: "EncounterBuildplates",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ChestRarity",
            table: "EncounterBuildplates",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "EncounterType",
            table: "EncounterBuildplates",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "MapIcon",
            table: "EncounterBuildplates",
            type: "text",
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<string>(
            name: "Name",
            table: "EncounterBuildplates",
            type: "text",
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<bool>(
            name: "Night",
            table: "EncounterBuildplates",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<Guid>(
            name: "PreviewObjectId",
            table: "EncounterBuildplates",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Rarity",
            table: "EncounterBuildplates",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "Weight",
            table: "EncounterBuildplates",
            type: "integer",
            nullable: false,
            defaultValue: 0);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AdventureLogicJson",
            table: "EncounterBuildplates");

        migrationBuilder.DropColumn(
            name: "ChestRarity",
            table: "EncounterBuildplates");

        migrationBuilder.DropColumn(
            name: "EncounterType",
            table: "EncounterBuildplates");

        migrationBuilder.DropColumn(
            name: "MapIcon",
            table: "EncounterBuildplates");

        migrationBuilder.DropColumn(
            name: "Name",
            table: "EncounterBuildplates");

        migrationBuilder.DropColumn(
            name: "Night",
            table: "EncounterBuildplates");

        migrationBuilder.DropColumn(
            name: "PreviewObjectId",
            table: "EncounterBuildplates");

        migrationBuilder.DropColumn(
            name: "Rarity",
            table: "EncounterBuildplates");

        migrationBuilder.DropColumn(
            name: "Weight",
            table: "EncounterBuildplates");
    }
}
