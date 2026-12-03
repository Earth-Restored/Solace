using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Solace.Db.Earth.Migrations;

/// <inheritdoc />
#pragma warning disable MA0048 // File name must match type name
#pragma warning disable CA1707 // Identifiers should not contain underscores
public partial class _20261203105429_AddJournalChallenges : Migration
#pragma warning restore CA1707 // Identifiers should not contain underscores
#pragma warning restore MA0048 // File name must match type name
{
    private static readonly string[] TypeIsEnabledColumns = ["Type", "IsEnabled"];
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Category",
            table: "Challenges",
            type: "integer",
            nullable: false,
            defaultValue: 3);

        migrationBuilder.AddColumn<string>(
            name: "CategoryKey",
            table: "Challenges",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Duration",
            table: "Challenges",
            type: "integer",
            nullable: false,
            defaultValue: 7);

        migrationBuilder.AddColumn<bool>(
            name: "IsEnabled",
            table: "Challenges",
            type: "boolean",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<int>(
            name: "Type",
            table: "Challenges",
            type: "integer",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.CreateIndex(
            name: "IX_Challenges_Type_IsEnabled",
            table: "Challenges",
            columns: TypeIsEnabledColumns);

        migrationBuilder.Sql("""
            UPDATE "SeedingHistory"
            SET "Key" = 'ChallengesData'
            WHERE "Key" = 'SeasonsData'
              AND NOT EXISTS (SELECT 1 FROM "SeedingHistory" WHERE "Key" = 'ChallengesData');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE "SeedingHistory"
            SET "Key" = 'SeasonsData'
            WHERE "Key" = 'ChallengesData'
              AND NOT EXISTS (SELECT 1 FROM "SeedingHistory" WHERE "Key" = 'SeasonsData');
            """);

        migrationBuilder.DropIndex(
            name: "IX_Challenges_Type_IsEnabled",
            table: "Challenges");

        migrationBuilder.DropColumn(
            name: "Category",
            table: "Challenges");

        migrationBuilder.DropColumn(
            name: "CategoryKey",
            table: "Challenges");

        migrationBuilder.DropColumn(
            name: "Duration",
            table: "Challenges");

        migrationBuilder.DropColumn(
            name: "IsEnabled",
            table: "Challenges");

        migrationBuilder.DropColumn(
            name: "Type",
            table: "Challenges");
    }
}
