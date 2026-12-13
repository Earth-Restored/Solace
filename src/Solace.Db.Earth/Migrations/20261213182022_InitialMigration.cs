using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable
namespace Solace.Db.Earth.Migrations;

/// <inheritdoc />
#pragma warning disable MA0048 // File name must match type name
#pragma warning disable CA1707 // Identifiers should not contain underscores
public partial class _20261213182022_InitialMigration : Migration
#pragma warning restore CA1707 // Identifiers should not contain underscores
#pragma warning restore MA0048 // File name must match type name
{
    private static readonly string[] TypeIsEnabledColumns = ["Type", "IsEnabled"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "EncounterBuildplates",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Size = table.Column<int>(type: "integer", nullable: false),
                Offset = table.Column<int>(type: "integer", nullable: false),
                BlocksPerMeter = table.Column<int>(type: "integer", nullable: false),
                ServerDataObjectId = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_EncounterBuildplates", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Profiles",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                WebPortalAccountId = table.Column<long>(type: "bigint", nullable: true),
                CreatedDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Username = table.Column<string>(type: "text", nullable: false),
                ProfilePictureUrl = table.Column<string>(type: "text", nullable: true),
                SkinImageData = table.Column<byte[]>(type: "bytea", maxLength: 16384, nullable: true),
                IsSkinSlim = table.Column<bool>(type: "boolean", nullable: false),
                Health = table.Column<int>(type: "integer", nullable: false),
                Experience = table.Column<int>(type: "integer", nullable: false),
                Level = table.Column<int>(type: "integer", nullable: false),
                Rubies = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Profiles", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "ResourcePackAssets",
            columns: table => new
            {
                Path = table.Column<string>(type: "text", nullable: false),
                Data = table.Column<byte[]>(type: "bytea", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ResourcePackAssets", x => x.Path);
            });

        migrationBuilder.CreateTable(
            name: "ResourcePackTranslations",
            columns: table => new
            {
                Language = table.Column<string>(type: "text", nullable: false),
                Key = table.Column<string>(type: "text", nullable: false),
                Value = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ResourcePackTranslations", x => new { x.Language, x.Key });
            });

        migrationBuilder.CreateTable(
            name: "Seasons",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                SeasonNumber = table.Column<int>(type: "integer", nullable: false),
                StartDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                EndDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                IsActive = table.Column<bool>(type: "boolean", nullable: false),
                Version = table.Column<int>(type: "integer", nullable: false),
                ExclusiveRewards = table.Column<string>(type: "jsonb", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Seasons", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Secrets",
            columns: table => new
            {
                Id = table.Column<string>(type: "text", nullable: false),
                Value = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Secrets", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "SeedingHistory",
            columns: table => new
            {
                Key = table.Column<string>(type: "text", nullable: false),
                SeededAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Version = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SeedingHistory", x => x.Key);
            });

        migrationBuilder.CreateTable(
            name: "SynthesizedResourcePacks",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                BuildNumber = table.Column<int>(type: "integer", nullable: false),
                VersionString = table.Column<string>(type: "text", nullable: false),
                ContentHash = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SynthesizedResourcePacks", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "TemplateBuildplates",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "text", nullable: false),
                Size = table.Column<int>(type: "integer", nullable: false),
                Offset = table.Column<int>(type: "integer", nullable: false),
                BlocksPerMeter = table.Column<int>(type: "integer", nullable: false),
                RequiredLevel = table.Column<int>(type: "integer", nullable: true),
                Order = table.Column<int>(type: "integer", nullable: true),
                Night = table.Column<bool>(type: "boolean", nullable: false),
                ServerDataObjectId = table.Column<Guid>(type: "uuid", nullable: false),
                PreviewObjectId = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TemplateBuildplates", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Tiles",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                ObjectStoreId = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Tiles", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "ActivityLogs",
            columns: table => new
            {
                ProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                EntryId = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                entity_type = table.Column<string>(type: "character varying(34)", maxLength: 34, nullable: false),
                ItemId = table.Column<Guid>(type: "uuid", nullable: true),
                Level = table.Column<int>(type: "integer", nullable: true),
                ChallengeId = table.Column<Guid>(type: "uuid", nullable: true),
                Duration = table.Column<int>(type: "integer", nullable: true),
                Order = table.Column<int>(type: "integer", nullable: true),
                IsFinalSeasonChallenge = table.Column<bool>(type: "boolean", nullable: true),
                Rewards = table.Column<string>(type: "jsonb", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ActivityLogs", x => new { x.ProfileId, x.EntryId });
                table.ForeignKey(
                    name: "FK_ActivityLogs_Profiles_ProfileId",
                    column: x => x.ProfileId,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Boosts",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ActiveBoosts = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Boosts", x => x.Id);
                table.ForeignKey(
                    name: "FK_Boosts_Profiles_Id",
                    column: x => x.Id,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "CraftingSlots",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Slots = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CraftingSlots", x => x.Id);
                table.ForeignKey(
                    name: "FK_CraftingSlots_Profiles_Id",
                    column: x => x.Id,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Hotbars",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Items = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Hotbars", x => x.Id);
                table.ForeignKey(
                    name: "FK_Hotbars_Profiles_Id",
                    column: x => x.Id,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "JournalEntries",
            columns: table => new
            {
                ProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                FirstSeen = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                LastSeen = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                AmountCollected = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_JournalEntries", x => new { x.ProfileId, x.ItemId });
                table.ForeignKey(
                    name: "FK_JournalEntries_Profiles_ProfileId",
                    column: x => x.ProfileId,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "NonStackableItems",
            columns: table => new
            {
                ProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                InstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                Wear = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NonStackableItems", x => new { x.ProfileId, x.ItemId, x.InstanceId });
                table.ForeignKey(
                    name: "FK_NonStackableItems_Profiles_ProfileId",
                    column: x => x.ProfileId,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProfileVersions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Profile = table.Column<int>(type: "integer", nullable: false),
                Inventory = table.Column<int>(type: "integer", nullable: false),
                Crafting = table.Column<int>(type: "integer", nullable: false),
                Smelting = table.Column<int>(type: "integer", nullable: false),
                Boosts = table.Column<int>(type: "integer", nullable: false),
                Buildplates = table.Column<int>(type: "integer", nullable: false),
                Journal = table.Column<int>(type: "integer", nullable: false),
                Challenges = table.Column<int>(type: "integer", nullable: false),
                Tokens = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProfileVersions", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProfileVersions_Profiles_Id",
                    column: x => x.Id,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "RedeemedTappables",
            columns: table => new
            {
                ProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                TappableId = table.Column<Guid>(type: "uuid", nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RedeemedTappables", x => new { x.ProfileId, x.TappableId });
                table.ForeignKey(
                    name: "FK_RedeemedTappables_Profiles_ProfileId",
                    column: x => x.ProfileId,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "SharedBuildplates",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                Size = table.Column<int>(type: "integer", nullable: false),
                Offset = table.Column<int>(type: "integer", nullable: false),
                BlocksPerMeter = table.Column<int>(type: "integer", nullable: false),
                Night = table.Column<bool>(type: "boolean", nullable: false),
                Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                BuildplateLastModifed = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                LastViewed = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                NumberOfTimesViewed = table.Column<int>(type: "integer", nullable: false),
                Hotbar = table.Column<string>(type: "text", nullable: false),
                ServerDataObjectId = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SharedBuildplates", x => x.Id);
                table.ForeignKey(
                    name: "FK_SharedBuildplates_Profiles_ProfileId",
                    column: x => x.ProfileId,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "SmeltingSlots",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Slots = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SmeltingSlots", x => x.Id);
                table.ForeignKey(
                    name: "FK_SmeltingSlots_Profiles_Id",
                    column: x => x.Id,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "StackableItems",
            columns: table => new
            {
                ProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                Count = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StackableItems", x => new { x.ProfileId, x.ItemId });
                table.ForeignKey(
                    name: "FK_StackableItems_Profiles_ProfileId",
                    column: x => x.ProfileId,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Tokens",
            columns: table => new
            {
                ProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                TokenId = table.Column<Guid>(type: "uuid", nullable: false),
                token_type = table.Column<string>(type: "character varying(34)", maxLength: 34, nullable: false),
                ChallengeId = table.Column<Guid>(type: "uuid", nullable: true),
                ExpirationTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                PreviousCount = table.Column<int>(type: "integer", nullable: true),
                CurrentCount = table.Column<int>(type: "integer", nullable: true),
                TotalThreshold = table.Column<int>(type: "integer", nullable: true),
                Category = table.Column<int>(type: "integer", nullable: true),
                SeasonId = table.Column<Guid>(type: "uuid", nullable: true),
                ItemId = table.Column<Guid>(type: "uuid", nullable: true),
                Level = table.Column<int>(type: "integer", nullable: true),
                Rewards = table.Column<string>(type: "jsonb", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Tokens", x => new { x.ProfileId, x.TokenId });
                table.ForeignKey(
                    name: "FK_Tokens_Profiles_ProfileId",
                    column: x => x.ProfileId,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Challenges",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                SeasonId = table.Column<Guid>(type: "uuid", nullable: true),
                Category = table.Column<int>(type: "integer", nullable: false),
                Duration = table.Column<int>(type: "integer", nullable: false),
                Type = table.Column<int>(type: "integer", nullable: false),
                CategoryKey = table.Column<string>(type: "text", nullable: true),
                IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                ParentId = table.Column<Guid>(type: "uuid", nullable: true),
                PrerequisiteIds = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                PrerequisiteLogicalCondition = table.Column<int>(type: "integer", nullable: false),
                Order = table.Column<int>(type: "integer", nullable: false),
                TotalThreshold = table.Column<int>(type: "integer", nullable: false),
                ObjectiveType = table.Column<int>(type: "integer", nullable: false),
                ObjectiveTarget = table.Column<Guid>(type: "uuid", nullable: true),
                IsFinalSeasonChallenge = table.Column<bool>(type: "boolean", nullable: false),
                Rewards = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Challenges", x => x.Id);
                table.ForeignKey(
                    name: "FK_Challenges_Seasons_SeasonId",
                    column: x => x.SeasonId,
                    principalTable: "Seasons",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "PlayerSeasonProgresses",
            columns: table => new
            {
                ProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                SeasonId = table.Column<Guid>(type: "uuid", nullable: false),
                ActiveSeasonChallengeId = table.Column<Guid>(type: "uuid", nullable: true),
                StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                IsCompleted = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlayerSeasonProgresses", x => new { x.ProfileId, x.SeasonId });
                table.ForeignKey(
                    name: "FK_PlayerSeasonProgresses_Profiles_ProfileId",
                    column: x => x.ProfileId,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_PlayerSeasonProgresses_Seasons_SeasonId",
                    column: x => x.SeasonId,
                    principalTable: "Seasons",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "PlayerBuildplates",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                TemplateId = table.Column<Guid>(type: "uuid", nullable: true),
                Name = table.Column<string>(type: "text", nullable: false),
                Size = table.Column<int>(type: "integer", nullable: false),
                Offset = table.Column<int>(type: "integer", nullable: false),
                BlocksPerMeter = table.Column<int>(type: "integer", nullable: false),
                Night = table.Column<bool>(type: "boolean", nullable: false),
                LastModified = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ServerDataObjectId = table.Column<Guid>(type: "uuid", nullable: false),
                PreviewObjectId = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlayerBuildplates", x => x.Id);
                table.ForeignKey(
                    name: "FK_PlayerBuildplates_Profiles_ProfileId",
                    column: x => x.ProfileId,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_PlayerBuildplates_TemplateBuildplates_TemplateId",
                    column: x => x.TemplateId,
                    principalTable: "TemplateBuildplates",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "PlayerChallengeProgresses",
            columns: table => new
            {
                ProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                ChallengeId = table.Column<Guid>(type: "uuid", nullable: false),
                CurrentCount = table.Column<int>(type: "integer", nullable: false),
                State = table.Column<int>(type: "integer", nullable: false),
                IsComplete = table.Column<bool>(type: "boolean", nullable: false),
                EndTimeUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                ClaimedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlayerChallengeProgresses", x => new { x.ProfileId, x.ChallengeId });
                table.ForeignKey(
                    name: "FK_PlayerChallengeProgresses_Challenges_ChallengeId",
                    column: x => x.ChallengeId,
                    principalTable: "Challenges",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_PlayerChallengeProgresses_Profiles_ProfileId",
                    column: x => x.ProfileId,
                    principalTable: "Profiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Challenges_SeasonId",
            table: "Challenges",
            column: "SeasonId");

        migrationBuilder.CreateIndex(
            name: "IX_Challenges_Type_IsEnabled",
            table: "Challenges",
            columns: TypeIsEnabledColumns);

        migrationBuilder.CreateIndex(
            name: "IX_PlayerBuildplates_ProfileId",
            table: "PlayerBuildplates",
            column: "ProfileId");

        migrationBuilder.CreateIndex(
            name: "IX_PlayerBuildplates_TemplateId",
            table: "PlayerBuildplates",
            column: "TemplateId");

        migrationBuilder.CreateIndex(
            name: "IX_PlayerChallengeProgresses_ChallengeId",
            table: "PlayerChallengeProgresses",
            column: "ChallengeId");

        migrationBuilder.CreateIndex(
            name: "IX_PlayerSeasonProgresses_SeasonId",
            table: "PlayerSeasonProgresses",
            column: "SeasonId");

        migrationBuilder.CreateIndex(
            name: "IX_Profiles_Username",
            table: "Profiles",
            column: "Username",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Profiles_WebPortalAccountId",
            table: "Profiles",
            column: "WebPortalAccountId");

        migrationBuilder.CreateIndex(
            name: "IX_Seasons_IsActive",
            table: "Seasons",
            column: "IsActive");

        migrationBuilder.CreateIndex(
            name: "IX_Seasons_SeasonNumber",
            table: "Seasons",
            column: "SeasonNumber",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_SharedBuildplates_ProfileId",
            table: "SharedBuildplates",
            column: "ProfileId");

        migrationBuilder.CreateIndex(
            name: "IX_SynthesizedResourcePacks_BuildNumber",
            table: "SynthesizedResourcePacks",
            column: "BuildNumber");

        CreateVersionFunction(migrationBuilder, "increment_profile_version", "Profile", "Id");
        CreateVersionTrigger(migrationBuilder, "Profiles", "trg_profiles_version", "increment_profile_version");

        CreateVersionFunction(migrationBuilder, "increment_inventory_version", "Inventory", "ProfileId");
        CreateVersionTrigger(migrationBuilder, "StackableItems", "trg_stackable_items_version", "increment_inventory_version");
        CreateVersionTrigger(migrationBuilder, "NonStackableItems", "trg_non_stackable_items_version", "increment_inventory_version");

        CreateVersionFunction(migrationBuilder, "increment_crafting_version", "Crafting", "Id");
        CreateVersionTrigger(migrationBuilder, "CraftingSlots", "trg_crafting_slots_version", "increment_crafting_version");

        CreateVersionFunction(migrationBuilder, "increment_smelting_version", "Smelting", "Id");
        CreateVersionTrigger(migrationBuilder, "SmeltingSlots", "trg_smelting_slots_version", "increment_smelting_version");

        CreateVersionFunction(migrationBuilder, "increment_boosts_version", "Boosts", "Id");
        CreateVersionTrigger(migrationBuilder, "Boosts", "trg_boosts_version", "increment_boosts_version");

        CreateVersionFunction(migrationBuilder, "increment_buildplates_version", "Buildplates", "ProfileId");
        CreateVersionTrigger(migrationBuilder, "PlayerBuildplates", "trg_buildplates_version", "increment_buildplates_version");

        CreateVersionFunction(migrationBuilder, "increment_journal_version", "Journal", "ProfileId");
        CreateVersionTrigger(migrationBuilder, "JournalEntries", "trg_journal_entries_version", "increment_journal_version");

        CreateVersionFunction(migrationBuilder, "increment_tokens_version", "Tokens", "ProfileId");
        CreateVersionTrigger(migrationBuilder, "Tokens", "trg_tokens_version", "increment_tokens_version");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        DropVersionTrigger(migrationBuilder, "Tokens", "trg_tokens_version");
        DropVersionFunction(migrationBuilder, "increment_tokens_version");

        DropVersionTrigger(migrationBuilder, "JournalEntries", "trg_journal_entries_version");
        DropVersionFunction(migrationBuilder, "increment_journal_version");

        DropVersionTrigger(migrationBuilder, "PlayerBuildplates", "trg_buildplates_version");
        DropVersionFunction(migrationBuilder, "increment_buildplates_version");

        DropVersionTrigger(migrationBuilder, "Boosts", "trg_boosts_version");
        DropVersionFunction(migrationBuilder, "increment_boosts_version");

        DropVersionTrigger(migrationBuilder, "SmeltingSlots", "trg_smelting_slots_version");
        DropVersionFunction(migrationBuilder, "increment_smelting_version");

        DropVersionTrigger(migrationBuilder, "CraftingSlots", "trg_crafting_slots_version");
        DropVersionFunction(migrationBuilder, "increment_crafting_version");

        DropVersionTrigger(migrationBuilder, "NonStackableItems", "trg_non_stackable_items_version");
        DropVersionTrigger(migrationBuilder, "StackableItems", "trg_stackable_items_version");
        DropVersionFunction(migrationBuilder, "increment_inventory_version");

        DropVersionTrigger(migrationBuilder, "Profiles", "trg_profiles_version");
        DropVersionFunction(migrationBuilder, "increment_profile_version");

        migrationBuilder.DropTable(
            name: "ActivityLogs");

        migrationBuilder.DropTable(
            name: "Boosts");

        migrationBuilder.DropTable(
            name: "CraftingSlots");

        migrationBuilder.DropTable(
            name: "EncounterBuildplates");

        migrationBuilder.DropTable(
            name: "Hotbars");

        migrationBuilder.DropTable(
            name: "JournalEntries");

        migrationBuilder.DropTable(
            name: "NonStackableItems");

        migrationBuilder.DropTable(
            name: "PlayerBuildplates");

        migrationBuilder.DropTable(
            name: "PlayerChallengeProgresses");

        migrationBuilder.DropTable(
            name: "PlayerSeasonProgresses");

        migrationBuilder.DropTable(
            name: "ProfileVersions");

        migrationBuilder.DropTable(
            name: "RedeemedTappables");

        migrationBuilder.DropTable(
            name: "ResourcePackAssets");

        migrationBuilder.DropTable(
            name: "ResourcePackTranslations");

        migrationBuilder.DropTable(
            name: "Secrets");

        migrationBuilder.DropTable(
            name: "SeedingHistory");

        migrationBuilder.DropTable(
            name: "SharedBuildplates");

        migrationBuilder.DropTable(
            name: "SmeltingSlots");

        migrationBuilder.DropTable(
            name: "StackableItems");

        migrationBuilder.DropTable(
            name: "SynthesizedResourcePacks");

        migrationBuilder.DropTable(
            name: "Tiles");

        migrationBuilder.DropTable(
            name: "Tokens");

        migrationBuilder.DropTable(
            name: "TemplateBuildplates");

        migrationBuilder.DropTable(
            name: "Challenges");

        migrationBuilder.DropTable(
            name: "Profiles");

        migrationBuilder.DropTable(
            name: "Seasons");
    }

    private static void CreateVersionFunction(MigrationBuilder migrationBuilder, string functionName, string columnName, string idColumnName)
        => migrationBuilder.Sql($"""
        CREATE OR REPLACE FUNCTION {functionName}()
        RETURNS TRIGGER AS $$
        BEGIN
            IF TG_OP = 'DELETE' THEN
                UPDATE "ProfileVersions"
                SET "{columnName}" = "{columnName}" + 1
                WHERE "Id" = OLD."{idColumnName}";
            ELSE
                UPDATE "ProfileVersions"
                SET "{columnName}" = "{columnName}" + 1
                WHERE "Id" = NEW."{idColumnName}";
            END IF;
            RETURN NULL;
        END;
        $$ LANGUAGE plpgsql;
        """);

    private static void CreateVersionTrigger(MigrationBuilder migrationBuilder, string tableName, string triggerName, string functionName)
        => migrationBuilder.Sql($"""
        CREATE TRIGGER {triggerName}
        AFTER INSERT OR UPDATE OR DELETE ON "{tableName}"
        FOR EACH ROW
        EXECUTE FUNCTION {functionName}();
        """);

    private static void DropVersionTrigger(MigrationBuilder migrationBuilder, string tableName, string triggerName)
        => migrationBuilder.Sql($"""
        DROP TRIGGER IF EXISTS "{triggerName}" ON "{tableName}";
        """);

    private static void DropVersionFunction(MigrationBuilder migrationBuilder, string functionName)
        => migrationBuilder.Sql($"""
        DROP FUNCTION IF EXISTS {functionName}();
        """);
}
