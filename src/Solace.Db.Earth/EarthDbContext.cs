using System.Text.Json;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Solace.Db.Earth.Models;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Common;
using Solace.Db.Earth.Models.Global;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Earth.Models.Player.Workshop;
using Solace.Db.Earth.Models.ResourcePacks;
using Solace.Db.Earth.Utils;

namespace Solace.Db.Earth;

public sealed class EarthDbContext : DbContext, IDataProtectionKeyContext
{
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;

#pragma warning disable IL2026
#pragma warning disable IL3050
    public EarthDbContext(DbContextOptions<EarthDbContext> options)
        : base(options)
    {
    }
#pragma warning restore IL3050
#pragma warning restore IL2026

    public DbSet<ProfileEF> Profiles { get; set; }

    public DbSet<ProfileVersions> ProfileVersions { get; set; }

    public DbSet<PlayerStatisticsEF> PlayerStatistics { get; set; }

    public DbSet<ActivityLogEntryEF> ActivityLogs { get; set; }

    public DbSet<BoostsEF> Boosts { get; set; }

    public DbSet<PlayerBuildplateEF> PlayerBuildplates { get; set; }

    public DbSet<HotbarEF> Hotbars { get; set; }

    public DbSet<StackableItemEF> StackableItems { get; set; }

    public DbSet<NonStackableItemInstanceEF> NonStackableItems { get; set; }

    public DbSet<ItemJournalEntryEF> JournalEntries { get; set; }

    public DbSet<RedeemedTappableEF> RedeemedTappables { get; set; }

    public DbSet<PlayerActiveAdventureEF> PlayerActiveAdventures { get; set; }

    public DbSet<TokenEF> Tokens { get; set; }

    public DbSet<CraftingSlotsEF> CraftingSlots { get; set; }

    public DbSet<SmeltingSlotsEF> SmeltingSlots { get; set; }

    public DbSet<EncounterBuildplateEF> EncounterBuildplates { get; set; }

    public DbSet<SharedBuildplateEF> SharedBuildplates { get; set; }

    public DbSet<TemplateBuildplateEF> TemplateBuildplates { get; set; }

    public DbSet<Tile> Tiles { get; set; }

    public DbSet<Secret> Secrets { get; set; }

    public DbSet<DataProtectionKey> DataProtectionKeys { get; set; } = null!;

    public DbSet<SeasonEF> Seasons { get; set; }

    public DbSet<ChallengeDefinitionEF> Challenges { get; set; }

    public DbSet<PlayerSeasonProgressEF> PlayerSeasonProgresses { get; set; }

    public DbSet<PlayerChallengeProgressEF> PlayerChallengeProgresses { get; set; }

    public DbSet<PlayerChallengeAssignmentEF> PlayerChallengeAssignments { get; set; }

    public DbSet<PlayerDailyLoginStateEF> PlayerDailyLoginStates { get; set; }

    public DbSet<SeedingHistory> SeedingHistory { get; set; }

    public DbSet<SeededEntity> SeededEntities { get; set; }

    public DbSet<SynthesizedResourcePackEF> SynthesizedResourcePacks { get; set; }

    public DbSet<ResourcePackAssetEF> ResourcePackAssets { get; set; }

    public DbSet<ResourcePackTranslationEF> ResourcePackTranslations { get; set; }

    public static EarthDbContext CreateFromConnection(string connectionString)
    {
        var optionsBuilder = new DbContextOptionsBuilder<EarthDbContext>();
        ConfigureBuilder(optionsBuilder, connectionString);

        return new EarthDbContext(optionsBuilder.Options);
    }

    public static void ConfigureBuilder(DbContextOptionsBuilder optionsBuilder, string connectionString)
    {
#pragma warning disable IDE0022 // Use expression body for method
        optionsBuilder.UseNpgsql(connectionString);
#pragma warning restore IDE0022 // Use expression body for method

        // optionsBuilder.UseModel(CompiledModels.EarthDbContextModel.Instance);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // ToJson gives these
#pragma warning disable CS8634 // The type cannot be used as type parameter in the generic type or method. Nullability of type argument doesn't match 'class' constraint.
#pragma warning disable IDE0058 // Expression value is never used
#pragma warning disable CS8621 // Nullability of reference types in return type doesn't match the target delegate (possibly because of nullability attributes).
#pragma warning disable CS8622 // Nullability of reference types in type of parameter doesn't match the target delegate (possibly because of nullability attributes).
        base.OnModelCreating(modelBuilder);

        // triggers
        // todo: bug when compiling - The given key 'EntityType: TokenEF Abstract' was not present in the dictionary.
        // modelBuilder.Entity<ProfileEF>(entity =>
        // {
        //     entity.ToTable("Profiles", tb => tb.HasTrigger("trg_profiles_version"));
        // });

        // modelBuilder.Entity<StackableItemEF>(entity =>
        // {
        //     entity.ToTable("StackableItems", tb => tb.HasTrigger("trg_stackable_items_version"));
        // });

        // modelBuilder.Entity<NonStackableItemInstanceEF>(entity =>
        // {
        //     entity.ToTable("NonStackableItems", tb => tb.HasTrigger("trg_non_stackable_items_version"));
        // });

        // modelBuilder.Entity<CraftingSlotsEF>(entity =>
        // {
        //     entity.ToTable("CraftingSlots", tb => tb.HasTrigger("trg_crafting_slots_version"));
        // });

        // modelBuilder.Entity<SmeltingSlotsEF>(entity =>
        // {
        //     entity.ToTable("SmeltingSlots", tb => tb.HasTrigger("trg_smelting_slots_version"));
        // });

        // modelBuilder.Entity<BoostsEF>(entity =>
        // {
        //     entity.ToTable("Boosts", tb => tb.HasTrigger("trg_boosts_version"));
        // });

        // modelBuilder.Entity<BuildplateEF>(entity =>
        // {
        //     entity.ToTable("PlayerBuildplates", tb => tb.HasTrigger("trg_buildplates_version"));
        // });

        // modelBuilder.Entity<ItemJournalEntryEF>(entity =>
        // {
        //     entity.ToTable("JournalEntries", tb => tb.HasTrigger("trg_journal_entries_version"));
        // });

        // todo: challenges once implemented

        // modelBuilder.Entity<TokenEF>(entity =>
        // {
        //     entity.ToTable("Tokens", tb => tb.HasTrigger("trg_tokens_version"));
        // });

        // profile
        modelBuilder.Entity<ProfileEF>()
            .HasIndex(a => a.Username)
            .IsUnique();

        modelBuilder.Entity<ProfileEF>()
            .HasIndex(a => a.WebPortalAccountId);

        var isNpgsql = Database.IsNpgsql();

        modelBuilder.Entity<ProfileEF>(entity =>
        {
            entity.Property(e => e.SkinImageData).HasMaxLength(16 * 1024);
            if (isNpgsql)
            {
                entity.Property<uint>("xmin").IsRowVersion();
            }
        });

        modelBuilder.Entity<ProfileEF>()
            .OwnsOne(x => x.Rubies, builder => builder.ToJson());

        modelBuilder.Entity<ProfileEF>()
            .HasOne(a => a.ProfileVersions)
            .WithOne(av => av.ProfileRef)
            .HasForeignKey<ProfileVersions>(av => av.Id)
            .OnDelete(DeleteBehavior.Cascade)
            .IsRequired();

        modelBuilder.Entity<ProfileEF>()
            .HasOne(profile => profile.Statistics)
            .WithOne(statistics => statistics.Profile)
            .HasForeignKey<PlayerStatisticsEF>(statistics => statistics.Id)
            .OnDelete(DeleteBehavior.Cascade)
            .IsRequired();

        modelBuilder.Entity<ProfileEF>()
            .HasMany(a => a.ActivityLogs)
            .WithOne(b => b.Profile)
            .HasForeignKey(b => b.ProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ProfileEF>()
            .HasOne(a => a.Boosts)
            .WithOne(b => b.Profile)
            .HasForeignKey<BoostsEF>(a => a.Id)
            .OnDelete(DeleteBehavior.Cascade)
            .IsRequired();

        modelBuilder.Entity<ProfileEF>()
            .HasMany(a => a.Buildplates)
            .WithOne(b => b.Profile)
            .HasForeignKey(b => b.ProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ProfileEF>()
            .HasOne(a => a.Hotbar)
            .WithOne(h => h.Profile)
            .HasForeignKey<HotbarEF>(h => h.Id)
            .OnDelete(DeleteBehavior.Cascade)
            .IsRequired();

        modelBuilder.Entity<ProfileEF>()
            .HasMany(a => a.StackableItems)
            .WithOne(b => b.Profile)
            .HasForeignKey(b => b.ProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ProfileEF>()
            .HasMany(a => a.NonStackableItems)
            .WithOne(b => b.Profile)
            .HasForeignKey(b => b.ProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ProfileEF>()
            .HasMany(a => a.JournalEntries)
            .WithOne(b => b.Profile)
            .HasForeignKey(b => b.ProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ProfileEF>()
            .HasMany(a => a.RedeemedTappables)
            .WithOne(b => b.Profile)
            .HasForeignKey(b => b.ProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ProfileEF>()
            .HasMany(a => a.Tokens)
            .WithOne(b => b.Profile)
            .HasForeignKey(b => b.ProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ProfileEF>()
            .HasOne(a => a.CraftingSlots)
            .WithOne(c => c.Profile)
            .HasForeignKey<CraftingSlotsEF>(c => c.Id)
            .OnDelete(DeleteBehavior.Cascade)
            .IsRequired();

        modelBuilder.Entity<ProfileEF>()
            .HasOne(a => a.SmeltingSlots)
            .WithOne(s => s.Profile)
            .HasForeignKey<SmeltingSlotsEF>(s => s.Id)
            .OnDelete(DeleteBehavior.Cascade)
            .IsRequired();

        modelBuilder.Entity<ProfileEF>()
            .HasMany(a => a.SharedBuildplates)
            .WithOne(s => s.Profile)
            .HasForeignKey(s => s.ProfileId)
            .OnDelete(DeleteBehavior.Cascade);

        // profile versions
        modelBuilder.Entity<ProfileVersions>()
            .ToTable("ProfileVersions");

        // activity log
        modelBuilder.Entity<ActivityLogEntryEF>()
            .HasDiscriminator<string>("entity_type")
            .HasValue<LevelUpEntryEF>("level_up")
            .HasValue<TappableEntryEF>("tappable_collected")
            .HasValue<JournalItemUnlockedEntryEF>("journal_item_unlocked")
            .HasValue<CraftingCompletedEntryEF>("crafting_completed")
            .HasValue<SmeltingCompletedEntryEF>("smelting_completed")
            .HasValue<BoostActivatedEntryEF>("boost_activated")
            .HasValue<ChallengeCompletedEntryEF>("challenge_completed")
            .HasValue<AdventurePlayedEntryEF>("adventure_played")
            .HasValue<PlayerDiedEntryEF>("player_died")
            .HasValue<CollectionGoalCompletedEntryEF>("collection_goal_completed")
            .HasValue<BoostMiniActivatedEntryEF>("boost_mini_activated")
            .HasValue<AdventureCrystalActivatedEntryEF>("adventure_crystal_activated")
            .HasValue<BuildplateSharedEntryEF>("buildplate_shared")
            .HasValue<SharedBuildplateViewedEntryEF>("shared_buildplate_viewed");

        modelBuilder.Entity<ActivityLogEntryEF>()
            .HasKey(e => new { e.ProfileId, e.EntryId, });

        modelBuilder.Entity<ActivityLogEntryEF>()
            .Property(e => e.EntryId)
            .ValueGeneratedOnAdd();

        modelBuilder.Entity<JournalItemUnlockedEntryEF>()
            .Property(e => e.ItemId)
            .HasColumnName("ItemId");

        modelBuilder.Entity<BoostActivatedEntryEF>()
            .Property(e => e.ItemId)
            .HasColumnName("ItemId");

        modelBuilder.Entity<BoostMiniActivatedEntryEF>()
            .Property(e => e.ItemId)
            .HasColumnName("ItemId");

        modelBuilder.Entity<AdventurePlayedEntryEF>()
            .Property(e => e.GameplayMode)
            .HasColumnName("GameplayMode");

        modelBuilder.Entity<ChallengeCompletedEntryEF>()
            .Property(e => e.ChallengeId)
            .HasColumnName("ChallengeId");

        modelBuilder.Entity<ChallengeCompletedEntryEF>()
            .Property(e => e.Duration)
            .HasColumnName("Duration");

        modelBuilder.Entity<ChallengeCompletedEntryEF>()
            .Property(e => e.Order)
            .HasColumnName("Order");

        modelBuilder.Entity<ChallengeCompletedEntryEF>()
            .Property(e => e.IsFinalSeasonChallenge)
            .HasColumnName("IsFinalSeasonChallenge");

        modelBuilder.Entity<RewardedActivityLogEntryEF>()
            .ComplexProperty(e => e.Rewards, ConfigureRewardsJson);

        // boosts
        if (isNpgsql)
        {
            modelBuilder.Entity<BoostsEF>()
                .Property<uint>("xmin")
                .IsRowVersion();
        }

        modelBuilder.Entity<BoostsEF>()
            .Property(x => x.ActiveBoosts)
            .HasConversion(
                v => JsonSerializer.Serialize(v, DbJsonContext.Default.ActiveBoostArray),
                v => JsonSerializer.Deserialize(v, DbJsonContext.Default.ActiveBoostArray)
                    ?? new BoostsEF.ActiveBoost?[5]
            )
            .Metadata.SetValueComparer(new ArrayValueComparer<BoostsEF.ActiveBoost>());

        modelBuilder.Entity<BoostsEF>()
            .Property(x => x.ActiveMiniFigs)
            .HasConversion(
                v => JsonSerializer.Serialize(v, DbJsonContext.Default.ActiveMiniFigArray),
                v => string.IsNullOrEmpty(v)
                    ? new BoostsEF.ActiveMiniFig?[5]
                    : JsonSerializer.Deserialize(v, DbJsonContext.Default.ActiveMiniFigArray)
                        ?? new BoostsEF.ActiveMiniFig?[5]
            )
            .Metadata.SetValueComparer(new ArrayValueComparer<BoostsEF.ActiveMiniFig>());

        modelBuilder.Entity<BoostsEF>()
            .Property(x => x.MiniFigRecords)
            .HasConversion(
                v => JsonSerializer.Serialize(v, DbJsonContext.Default.DictionaryStringDictionaryStringMiniFigRecord),
                v => string.IsNullOrEmpty(v)
                    ? new Dictionary<string, Dictionary<string, BoostsEF.MiniFigRecord>>(StringComparer.Ordinal)
                    : JsonSerializer.Deserialize(v, DbJsonContext.Default.DictionaryStringDictionaryStringMiniFigRecord)
                        ?? new Dictionary<string, Dictionary<string, BoostsEF.MiniFigRecord>>(StringComparer.Ordinal)
            )
            .Metadata.SetValueComparer(new MiniFigRecordsValueComparer());

        // hotbar
        modelBuilder.Entity<HotbarEF>()
            .Property(x => x.Items)
            .HasConversion(
                v => JsonSerializer.Serialize(v, DbJsonContext.Default.ItemArray),
                v => JsonSerializer.Deserialize<HotbarEF.Item?[]>(v, DbJsonContext.Default.ItemArray) ?? new HotbarEF.Item?[7]
            )
            .Metadata.SetValueComparer(new ArrayValueComparer<HotbarEF.Item>());

        // inventory
        modelBuilder.Entity<StackableItemEF>()
            .HasKey(x => new { x.ProfileId, x.ItemId, });

        modelBuilder.Entity<NonStackableItemInstanceEF>()
            .HasKey(x => new { x.ProfileId, x.ItemId, x.InstanceId, });

        // journal
        modelBuilder.Entity<ItemJournalEntryEF>()
            .HasKey(x => new { x.ProfileId, x.ItemId, });

        // player buildplates
        modelBuilder.Entity<PlayerBuildplateEF>(builder =>
        {
            builder.HasIndex(pb => pb.TemplateId)
                .IsUnique(false);
        });

        // redeemed tappables
        modelBuilder.Entity<RedeemedTappableEF>()
            .HasKey(x => new { x.ProfileId, x.TappableId, });

        // player active adventures (crystals)
        modelBuilder.Entity<PlayerActiveAdventureEF>(builder =>
        {
            builder.HasKey(x => x.Id);
            builder.HasIndex(x => new { x.ProfileId, x.ExpirationTime });
            builder.HasOne(x => x.Profile)
                .WithMany()
                .HasForeignKey(x => x.ProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // template buildplates
        modelBuilder.Entity<TemplateBuildplateEF>()
            .HasMany(a => a.PlayerBuildplates)
            .WithOne(b => b.Template)
            .HasForeignKey(b => b.TemplateId)
            .OnDelete(DeleteBehavior.SetNull);

        // tokens
        modelBuilder.Entity<TokenEF>()
            .HasDiscriminator<string>("token_type")
            .HasValue<LevelUpTokenEF>("level_up")
            .HasValue<JournalItemUnlockedTokenEF>("journal_item_unlocked")
            .HasValue<FTUESeasonsTokenEF>("ftue_seasons")
            .HasValue<NewSeasonNotificationTokenEF>("new_season_notification")
            .HasValue<OOBESeasonChallengeSelectedTokenEF>("oobe_season_challenge_selected")
            .HasValue<ChallengeProgressTokenEF>("challenge_progress")
            .HasValue<ChallengeCompleteTokenEF>("challenge_complete")
            .HasValue<AdventureRewardTokenEF>("adventure_reward")
            .HasValue<TutorialTokenEF>("tutorial");

        modelBuilder.Entity<TokenEF>()
            .HasKey(e => new { e.ProfileId, e.TokenId, });

        modelBuilder.Entity<TokenEF>()
            .Property(e => e.TokenId)
            .ValueGeneratedOnAdd();

        modelBuilder.Entity<RewardedTokenEF>()
            .ComplexProperty(e => e.Rewards, ConfigureRewardsJson);

        modelBuilder.Entity<FTUESeasonsTokenEF>()
            .Property(e => e.SeasonId)
            .HasColumnName("SeasonId");

        modelBuilder.Entity<NewSeasonNotificationTokenEF>()
            .Property(e => e.SeasonId)
            .HasColumnName("SeasonId");

        modelBuilder.Entity<ChallengeProgressTokenEF>()
            .Property(e => e.ChallengeId)
            .HasColumnName("ChallengeId");

        modelBuilder.Entity<ChallengeProgressTokenEF>()
            .Property(e => e.ReferenceId)
            .HasColumnName("ReferenceId");

        modelBuilder.Entity<ChallengeCompleteTokenEF>()
            .Property(e => e.ChallengeId)
            .HasColumnName("ChallengeId");

        modelBuilder.Entity<TutorialTokenEF>()
            .Property(e => e.Properties)
            .HasConversion(
                v => v == null ? null : JsonSerializer.Serialize(v, DbJsonContext.Default.TutorialTokenProperties),
                v => string.IsNullOrEmpty(v) ? null : JsonSerializer.Deserialize(v, DbJsonContext.Default.TutorialTokenProperties)
            );

        // crafting slots
        modelBuilder.Ignore<CraftingSlotEF.ActiveCraftingJob>();

        if (isNpgsql)
        {
            modelBuilder.Entity<CraftingSlotsEF>()
                .Property<uint>("xmin")
                .IsRowVersion();
        }

        modelBuilder.Entity<CraftingSlotsEF>()
            .Property(x => x.Slots)
            .HasConversion(
                v => JsonSerializer.Serialize(v, DbJsonContext.Default.CraftingSlotEFArray),
                v => JsonSerializer.Deserialize(v, DbJsonContext.Default.CraftingSlotEFArray) ?? new CraftingSlotEF[] { new(), new(), new(), }
            )
            .Metadata.SetValueComparer(new ArrayValueComparer<CraftingSlotEF>());

        // smelting slots
        modelBuilder.Ignore<SmeltingSlotEF.ActiveSmeltingJob>();
        modelBuilder.Ignore<SmeltingSlotEF.BurningR>();
        modelBuilder.Ignore<SmeltingSlotEF.Fuel>();

        if (isNpgsql)
        {
            modelBuilder.Entity<SmeltingSlotsEF>()
                .Property<uint>("xmin")
                .IsRowVersion();
        }

        modelBuilder.Entity<SmeltingSlotsEF>()
            .Property(x => x.Slots)
            .HasConversion(
                v => JsonSerializer.Serialize(v, DbJsonContext.Default.SmeltingSlotEFArray),
                v => JsonSerializer.Deserialize(v, DbJsonContext.Default.SmeltingSlotEFArray) ?? new SmeltingSlotEF[] { new(), new(), new(), }
            )
            .Metadata.SetValueComparer(new ArrayValueComparer<SmeltingSlotEF>());

        // shared buildplates
        modelBuilder.Entity<SharedBuildplateEF>()
            .Property(x => x.Hotbar)
            .HasConversion(
                v => JsonSerializer.Serialize(v, DbJsonContext.Default.HotbarItemArray),
                v => JsonSerializer.Deserialize<SharedBuildplateEF.HotbarItem?[]>(v, DbJsonContext.Default.HotbarItemArray) ?? new SharedBuildplateEF.HotbarItem?[7]
            )
            .Metadata.SetValueComparer(new ArrayValueComparer<SharedBuildplateEF.HotbarItem>());

        // seasons
        modelBuilder.Entity<SeasonEF>(builder =>
        {
            builder.HasKey(s => s.Id);
            builder.HasIndex(s => s.SeasonNumber).IsUnique();
            builder.HasIndex(s => s.IsActive);
            builder.HasMany(s => s.Challenges)
                .WithOne(c => c.Season)
                .HasForeignKey(c => c.SeasonId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.ComplexProperty(s => s.ExclusiveRewards, ConfigureRewardsJson);
        });

        // challenges
        modelBuilder.Entity<ChallengeDefinitionEF>(builder =>
        {
            builder.HasKey(c => c.Id);
            builder.HasIndex(c => c.SeasonId);
            builder.HasIndex(c => new { c.Type, c.IsEnabled });
            builder.HasIndex(c => new { c.Duration, c.IsEnabled });

            builder.ComplexProperty(c => c.Rewards, ConfigureRewardsJson);
        });

        // player season progress
        modelBuilder.Entity<PlayerSeasonProgressEF>(builder =>
        {
            builder.HasKey(p => new { p.ProfileId, p.SeasonId });
            if (isNpgsql)
            {
                builder.Property<uint>("xmin").IsRowVersion();
            }

            builder.HasOne(p => p.Profile)
                .WithMany(p => p.SeasonProgresses)
                .HasForeignKey(p => p.ProfileId)
                .OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(p => p.Season)
                .WithMany()
                .HasForeignKey(p => p.SeasonId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // player challenge progress
        modelBuilder.Entity<PlayerChallengeProgressEF>(builder =>
        {
            builder.HasKey(p => new { p.ProfileId, p.ChallengeId });
            if (isNpgsql)
            {
                builder.Property<uint>("xmin").IsRowVersion();
            }

            builder.HasOne(p => p.Profile)
                .WithMany(p => p.ChallengeProgresses)
                .HasForeignKey(p => p.ProfileId)
                .OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(p => p.Challenge)
                .WithMany()
                .HasForeignKey(p => p.ChallengeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // player challenge assignments (Daily, Tappable, SignIn)
        modelBuilder.Entity<PlayerChallengeAssignmentEF>(builder =>
        {
            builder.HasKey(assignment => new { assignment.ProfileId, assignment.InstanceId });
            if (isNpgsql)
            {
                builder.Property<uint>("xmin").IsRowVersion();
            }

            builder.HasIndex(assignment => new { assignment.ProfileId, assignment.Duration });
            builder.HasIndex(assignment => new { assignment.ProfileId, assignment.EndTimeUtc });
            builder.HasOne(assignment => assignment.Profile)
                .WithMany(profile => profile.ChallengeAssignments)
                .HasForeignKey(assignment => assignment.ProfileId)
                .OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(assignment => assignment.Challenge)
                .WithMany()
                .HasForeignKey(assignment => assignment.ChallengeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // player daily login state
        modelBuilder.Entity<PlayerDailyLoginStateEF>(builder =>
        {
            builder.HasKey(state => state.ProfileId);
            if (isNpgsql)
            {
                builder.Property<uint>("xmin").IsRowVersion();
            }

            builder.HasOne(state => state.Profile)
                .WithOne(profile => profile.DailyLoginState)
                .HasForeignKey<PlayerDailyLoginStateEF>(state => state.ProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // seeding history
        modelBuilder.Entity<SeedingHistory>(builder =>
        {
            builder.HasKey(h => h.Key);

            builder.Property(e => e.Version)
                .HasConversion(
                    v => v.ToString(),
                    v => Version.Parse(v)
                );
        });

        modelBuilder.Entity<SeededEntity>(builder =>
        {
            builder.HasKey(e => new { e.EntityType, e.EntityKey });
        });

        // synthesized resource packs
        modelBuilder.Entity<SynthesizedResourcePackEF>(builder =>
        {
            builder.HasKey(p => p.Id);
            builder.HasIndex(p => p.BuildNumber);
        });

        // resource pack assets
        modelBuilder.Entity<ResourcePackAssetEF>(builder =>
        {
            builder.HasKey(a => a.Path);
        });

        // resource pack translations
        modelBuilder.Entity<ResourcePackTranslationEF>(builder =>
        {
            builder.HasKey(t => new { t.Language, t.Key });
        });
#pragma warning restore CS8622 // Nullability of reference types in type of parameter doesn't match the target delegate (possibly because of nullability attributes).
#pragma warning restore CS8621 // Nullability of reference types in return type doesn't match the target delegate (possibly because of nullability attributes).
#pragma warning restore IDE0058 // Expression value is never used
#pragma warning restore CS8634 // The type cannot be used as type parameter in the generic type or method. Nullability of type argument doesn't match 'class' constraint.
    }

    private static void ConfigureRewardsJson(ComplexPropertyBuilder<Rewards> complexPropertyBuilder)
    {
        complexPropertyBuilder.ToJson();

        complexPropertyBuilder.Property(rewards => rewards.Items)
            .HasConversion(
                items => JsonSerializer.Serialize(items, DbJsonContext.Default.DictionaryGuidInt32),
                json => JsonSerializer.Deserialize(json, DbJsonContext.Default.DictionaryGuidInt32) ?? new Dictionary<Guid, int>()
            )
            .Metadata.SetValueComparer(new DictionaryGuidIntValueComparer());

        complexPropertyBuilder.ComplexCollection(rewards => rewards.Challenges);
    }

    [Obsolete("Make sure to only call from the DeleteAll endpoint", false)]
    public async Task DeleteAllAsync(CancellationToken cancellationToken = default)
    {
        var ctx = this;  // todo: bug - needed for compiled queries - https://github.com/dotnet/efcore/issues/35887
        var cancellationTokenL = cancellationToken;

        await ctx.Profiles.ExecuteDeleteAsync(cancellationTokenL);

        await ctx.EncounterBuildplates.ExecuteDeleteAsync(cancellationTokenL);
        await ctx.TemplateBuildplates.ExecuteDeleteAsync(cancellationTokenL);
        await ctx.Tiles.ExecuteDeleteAsync(cancellationTokenL);
    }

    public async Task EnsureAccountExists(Guid id)
    {
        var ctx = this;  // todo: bug - needed for compiled queries - https://github.com/dotnet/efcore/issues/35887
        var idL = id;

        if (await ctx.Profiles.AnyAsync(account => account.Id == idL))
        {
            return;
        }

        await InitAccountAndAddToDb(id, null);
    }

    public async Task<ProfileEF> GetOrCreateAccount(Guid id, long? webPortalAccountId, string? username = null)
    {
        var ctx = this;  // todo: bug - needed for compiled queries - https://github.com/dotnet/efcore/issues/35887
        var idL = id;

        var account = await ctx.Profiles.FirstOrDefaultAsync(account => account.Id == idL);

        if (account is not null)
        {
            return account;
        }

        return await InitAccountAndAddToDb(id, webPortalAccountId, username);
    }

    private async Task<ProfileEF> InitAccountAndAddToDb(Guid id, long? webPortalAccountId, string? username = null)
    {
        var account = new ProfileEF()
        {
            Id = id,
            WebPortalAccountId = webPortalAccountId,
            CreatedDate = TimeProvider.GetUtcNow(),
            Username = string.IsNullOrEmpty(username) ? $"player_{id:N}" : username,
        };

        account.ProfileVersions = new ProfileVersions() { Id = id, ProfileRef = account, };
        account.Statistics = new PlayerStatisticsEF() { Id = id, Profile = account, };
        account.Boosts = new BoostsEF() { Id = id, Profile = account, };
        account.Hotbar = new HotbarEF() { Id = id, Profile = account, };
        account.CraftingSlots = new CraftingSlotsEF() { Id = id, Profile = account, };
        account.SmeltingSlots = new SmeltingSlotsEF() { Id = id, Profile = account, };

        TutorialTokenSeeder.SeedNewProfile(account);

        var ctx = this;  // todo: bug - needed for compiled queries - https://github.com/dotnet/efcore/issues/35887

        ctx.Profiles.Add(account);

        await SaveChangesAsync();

        return account;
    }
}
