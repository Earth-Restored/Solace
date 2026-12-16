using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Solace.Db.Earth.Migrations;

/// <inheritdoc />
#pragma warning disable MA0048 // File name must match type name
#pragma warning disable CA1707 // Identifiers should not contain underscores
public partial class _20261215105507_AddDailyTappableAndSignInChallenges : Migration
#pragma warning restore CA1707 // Identifiers should not contain underscores
#pragma warning restore MA0048 // File name must match type name
{
    private static readonly string[] DurationIsEnabledColumns = ["Duration", "IsEnabled"];
    private static readonly string[] ProfileDurationColumns = ["ProfileId", "Duration"];
    private static readonly string[] ProfileEndTimeUtcColumns = ["ProfileId", "EndTimeUtc"];
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ReferenceId",
            table: "Tokens",
            type: "uuid",
            nullable: true);

        migrationBuilder.Sql("""
            UPDATE "Tokens"
            SET "ReferenceId" = "ChallengeId"
            WHERE token_type = 'challenge_progress' AND "ReferenceId" IS NULL;
            """);

        migrationBuilder.AddColumn<string>(
            name: "ObjectiveMetadata",
            table: "Challenges",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Rarity",
            table: "Challenges",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Weight",
            table: "Challenges",
            type: "integer",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.CreateTable(
            name: "PlayerChallengeAssignments",
            columns: table => new
            {
                InstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                ProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                ChallengeId = table.Column<Guid>(type: "uuid", nullable: false),
                ParentInstanceId = table.Column<Guid>(type: "uuid", nullable: true),
                GroupId = table.Column<Guid>(type: "uuid", nullable: false),
                PrerequisiteInstanceIds = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                Duration = table.Column<int>(type: "integer", nullable: false),
                Order = table.Column<int>(type: "integer", nullable: false),
                CurrentCount = table.Column<int>(type: "integer", nullable: false),
                State = table.Column<int>(type: "integer", nullable: false),
                IsComplete = table.Column<bool>(type: "boolean", nullable: false),
                AssignedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                EndTimeUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                ClaimedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlayerChallengeAssignments", x => new { x.ProfileId, x.InstanceId });
                table.ForeignKey(
                    name: "FK_PlayerChallengeAssignments_Challenges_ChallengeId",
                    column: x => x.ChallengeId,
                    principalTable: "Challenges",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_PlayerChallengeAssignments_Profiles_ProfileId",
                    column: x => x.ProfileId,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "PlayerDailyLoginStates",
            columns: table => new
            {
                ProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                CurrentCycleId = table.Column<Guid>(type: "uuid", nullable: false),
                RootInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                CurrentDay = table.Column<int>(type: "integer", nullable: false),
                LastLoginDateUtc = table.Column<DateOnly>(type: "date", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlayerDailyLoginStates", x => x.ProfileId);
                table.ForeignKey(
                    name: "FK_PlayerDailyLoginStates_Profiles_ProfileId",
                    column: x => x.ProfileId,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Challenges_Duration_IsEnabled",
            table: "Challenges",
            columns: DurationIsEnabledColumns);

        migrationBuilder.CreateIndex(
            name: "IX_PlayerChallengeAssignments_ChallengeId",
            table: "PlayerChallengeAssignments",
            column: "ChallengeId");

        migrationBuilder.CreateIndex(
            name: "IX_PlayerChallengeAssignments_ProfileId_Duration",
            table: "PlayerChallengeAssignments",
            columns: ProfileDurationColumns);

        migrationBuilder.CreateIndex(
            name: "IX_PlayerChallengeAssignments_ProfileId_EndTimeUtc",
            table: "PlayerChallengeAssignments",
            columns: ProfileEndTimeUtcColumns);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PlayerChallengeAssignments");

        migrationBuilder.DropTable(
            name: "PlayerDailyLoginStates");

        migrationBuilder.DropIndex(
            name: "IX_Challenges_Duration_IsEnabled",
            table: "Challenges");

        migrationBuilder.DropColumn(
            name: "ReferenceId",
            table: "Tokens");

        migrationBuilder.DropColumn(
            name: "ObjectiveMetadata",
            table: "Challenges");

        migrationBuilder.DropColumn(
            name: "Rarity",
            table: "Challenges");

        migrationBuilder.DropColumn(
            name: "Weight",
            table: "Challenges");
    }
}
