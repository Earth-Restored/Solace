using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Solace.Common.Asp;
using Solace.Common.Asp.Auth;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Global;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Playfab;
using Solace.Db.Playfab.Models.Items;
using Solace.Db.Setup;
using Solace.ServiceDefaults;
using Solace.WebPortal.Data;

namespace Solace.Db.Tests;

public sealed class PostgresMigrationsAndContextsTests
{
    [Test]
    public async Task DbSetupHost_MigratesAllThreeDatabasesFromScratch()
    {
        var pg = await PostgresTestContainer.GetSharedAsync();
        var earthDb = await pg.CreateDatabaseAsync("earth");
        var playfabDb = await pg.CreateDatabaseAsync("playfab");
        var webDb = await pg.CreateDatabaseAsync("web");

        var opts = new SolaceServiceHostOptions
        {
            DisableOpenTelemetry = true,
            LoggerFactory = NullLoggerFactory.Instance,
            Configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["ConnectionStrings:EarthDb"] = pg.GetConnectionString(earthDb),
                ["ConnectionStrings:PlayfabDb"] = pg.GetConnectionString(playfabDb),
                ["ConnectionStrings:WebPortalDb"] = pg.GetConnectionString(webDb),
            },
        };

        await DbSetupHost.RunAsync(opts);

        // Verify no pending migrations remain on all 3 contexts
        var earthOpts = new DbContextOptionsBuilder<EarthDbContext>();
        EarthDbContext.ConfigureBuilder(earthOpts, pg.GetConnectionString(earthDb));
        await using var earthCtx = new EarthDbContext(earthOpts.Options);
        await Assert.That((await earthCtx.Database.GetPendingMigrationsAsync()).Count()).IsEqualTo(0);

        var pfOpts = new DbContextOptionsBuilder<PlayfabDbContext>();
        PlayfabDbContext.ConfigureBuilder(pfOpts, pg.GetConnectionString(playfabDb));
        await using var pfCtx = new PlayfabDbContext(pfOpts.Options);
        await Assert.That((await pfCtx.Database.GetPendingMigrationsAsync()).Count()).IsEqualTo(0);

        var services = new ServiceCollection();
        services.Configure<IdentityOptions>(o => o.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        services.AddDbContext<ApplicationDbContext>(o => ApplicationDbContext.ConfigureBuilder(o, pg.GetConnectionString(webDb)));
        await using var sp = services.BuildServiceProvider();
        await using var scope = sp.CreateAsyncScope();
        var webCtx = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await Assert.That((await webCtx.Database.GetPendingMigrationsAsync()).Count()).IsEqualTo(0);
    }

    [Test]
    public async Task EarthDbContext_AccountLifecycle_TemplateSetNull_And_PartialSecretsOnConflict()
    {
        var pg = await PostgresTestContainer.GetSharedAsync();
        var earthDb = await pg.CreateDatabaseAsync("earth_ctx");

        var earthOpts = new DbContextOptionsBuilder<EarthDbContext>();
        EarthDbContext.ConfigureBuilder(earthOpts, pg.GetConnectionString(earthDb));

        await using var ctx = new EarthDbContext(earthOpts.Options);
        await ctx.Database.MigrateAsyncWithLock();

        // Partial secrets pre-seeded: ON CONFLICT DO NOTHING should keep existing secret while generating missing ones
        var existingSecretValue = Convert.ToBase64String(Enumerable.Repeat((byte)0xAB, 32).ToArray());
        ctx.Secrets.Add(new Secret { Id = CryptoSecrets.LoginUserTokenName, Value = existingSecretValue });
        await ctx.SaveChangesAsync();

        var secrets = await ctx.GetOrInitializeSecretsAsync();
        await Assert.That(secrets.LoginUserTokenSecret.SequenceEqual(Enumerable.Repeat((byte)0xAB, 32))).IsTrue();
        await Assert.That(await ctx.Secrets.CountAsync()).IsEqualTo(CryptoSecrets.AllNames.Length);

        // Account creation idempotency + TemplateBuildplate SetNull on PlayerBuildplate
        var accountId = Guid.NewGuid();
        var profile = await ctx.GetOrCreateAccount(accountId, null);
        await Assert.That(profile.Id).IsEqualTo(accountId);

        var templateId = Guid.NewGuid();
        ctx.TemplateBuildplates.Add(new TemplateBuildplateEF
        {
            Id = templateId,
            Name = "Template 1",
            Size = 16,
            Offset = 63,
            BlocksPerMeter = 33,
            Night = false,
            ServerDataObjectId = Guid.NewGuid(),
            PreviewObjectId = Guid.NewGuid(),
            Order = 1,
        });
        var bpId = Guid.NewGuid();
        ctx.PlayerBuildplates.Add(new PlayerBuildplateEF
        {
            Id = bpId,
            ProfileId = accountId,
            TemplateId = templateId,
            Name = "Player Plate",
            Size = 16,
            Offset = 63,
            BlocksPerMeter = 33,
            Night = false,
            ServerDataObjectId = Guid.NewGuid(),
            PreviewObjectId = Guid.NewGuid(),
            LastModified = DateTimeOffset.UtcNow,
        });
        await ctx.SaveChangesAsync();

        var template = await ctx.TemplateBuildplates.SingleAsync(t => t.Id == templateId);
        ctx.TemplateBuildplates.Remove(template);
        await ctx.SaveChangesAsync();

        var reloadedBp = await ctx.PlayerBuildplates.AsNoTracking().SingleAsync(b => b.Id == bpId);
        await Assert.That(reloadedBp.TemplateId).IsNull();

#pragma warning disable CS0618
        await ctx.DeleteAllAsync();
#pragma warning restore CS0618
        await Assert.That(await ctx.Profiles.CountAsync()).IsEqualTo(0);
    }

    [Test]
    public async Task PlayfabDbContext_TphItemDataAndCascadeDelete()
    {
        var pg = await PostgresTestContainer.GetSharedAsync();
        var pfDb = await pg.CreateDatabaseAsync("pf_ctx");

        var pfOpts = new DbContextOptionsBuilder<PlayfabDbContext>();
        PlayfabDbContext.ConfigureBuilder(pfOpts, pg.GetConnectionString(pfDb));

        await using var ctx = new PlayfabDbContext(pfOpts.Options);
        await ctx.Database.MigrateAsyncWithLock();

        var itemId = Guid.NewGuid();
        ctx.Items.Add(new ItemEF
        {
            Id = itemId,
            Purchasable = true,
            Title = "Test Plate",
            Description = "Desc",
            CreationDate = DateTime.UtcNow,
            LastModifiedDate = DateTime.UtcNow,
            StartDate = DateTime.UtcNow,
            SourceEntityId = "src",
            CreatorEntityId = "creator",
            Tags = ["tag1"],
            Keywords = [],
            ItemReferences = [],
            TitleTranslations = new Dictionary<string, string>(StringComparer.Ordinal) { ["en-US"] = "Test Plate" },
            DescriptionTranslations = new Dictionary<string, string>(StringComparer.Ordinal) { ["en-US"] = "Desc" },
            Data = new BuildplateDataEF
            {
                BuildplateId = Guid.NewGuid(),
                Cost = 100,
                Size = BuildplateSizeEF.Medium,
                UnlockLevel = 1,
                Rarity = RarityEF.Common,
                Version = new Version(1, 0, 0),
            },
        });
        await ctx.SaveChangesAsync();

        var loaded = await ctx.Items.Include(i => i.Data).SingleAsync(i => i.Id == itemId);
        await Assert.That(loaded.Data).IsTypeOf<BuildplateDataEF>();
        await Assert.That(((BuildplateDataEF)loaded.Data!).Version).IsEqualTo(new Version(1, 0, 0));

        ctx.Items.Remove(loaded);
        await ctx.SaveChangesAsync();
        await Assert.That(await ctx.ItemData.CountAsync()).IsEqualTo(0);
    }

    [Test]
    public async Task EarthDbContext_XminConcurrencyTokens_PreventConcurrentRubyDoubleSpendAndSlotRace()
    {
        var pg = await PostgresTestContainer.GetSharedAsync();
        var earthDb = await pg.CreateDatabaseAsync("earth_concurrency");

        var earthOpts = new DbContextOptionsBuilder<EarthDbContext>();
        EarthDbContext.ConfigureBuilder(earthOpts, pg.GetConnectionString(earthDb));

        var accountId = Guid.NewGuid();
        await using (var setupCtx = new EarthDbContext(earthOpts.Options))
        {
            await setupCtx.Database.MigrateAsyncWithLock();
            var profile = await setupCtx.GetOrCreateAccount(accountId, null);
            profile.Rubies.Earned = 100;
            await setupCtx.SaveChangesAsync();
        }

        // Two concurrent contexts load the same ProfileEF and attempt to spend 100 rubies each
        await using var ctx1 = new EarthDbContext(earthOpts.Options);
        await using var ctx2 = new EarthDbContext(earthOpts.Options);

        var p1 = await ctx1.Profiles.AsTracking().FirstAsync(p => p.Id == accountId);
        var p2 = await ctx2.Profiles.AsTracking().FirstAsync(p => p.Id == accountId);

        await Assert.That(p1.Rubies.Spend(100)).IsTrue();
        await Assert.That(p2.Rubies.Spend(100)).IsTrue();

        await ctx1.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ctx2.SaveChangesAsync());

        // Two concurrent contexts load the same CraftingSlotsEF and attempt to mutate slot 0
        var c1 = await ctx1.CraftingSlots.AsTracking().FirstAsync(c => c.Id == accountId);
        var c2 = await ctx2.CraftingSlots.AsTracking().FirstAsync(c => c.Id == accountId);

        c1.Slots[0].Locked = false;
        c2.Slots[0].Locked = false;

        await ctx1.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ctx2.SaveChangesAsync());
    }
}
