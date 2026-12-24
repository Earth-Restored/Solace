using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Solace.Db.Earth.Migrations;

/// <inheritdoc />
public partial class _20261223205911_AddAdventureRewardToken : Migration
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
