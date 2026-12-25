using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Solace.Db.Earth.Migrations;

/// <inheritdoc />
#pragma warning disable MA0048 // File name must match type name
#pragma warning disable CA1707 // Identifiers should not contain underscores
public partial class _20261223205911_AddAdventureRewardToken : Migration
#pragma warning restore CA1707 // Identifiers should not contain underscores
#pragma warning restore MA0048 // File name must match type name
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "InstanceId",
            table: "Tokens",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "PlayerDied",
            table: "Tokens",
            type: "boolean",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "InstanceId",
            table: "Tokens");

        migrationBuilder.DropColumn(
            name: "PlayerDied",
            table: "Tokens");
    }
}
