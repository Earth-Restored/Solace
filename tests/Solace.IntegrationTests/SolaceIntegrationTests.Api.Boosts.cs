using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Player;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    private static readonly Guid AdventureXpPotionItemId = Guid.Parse("acb80f32-4e45-4f59-a203-c297e717f62f");
    private static readonly Guid MaxHealthPotionItemId = Guid.Parse("29d26deb-3f14-410f-af59-a492a21406bb");
    private static readonly Guid TappableRadius2PotionItemId = Guid.Parse("89726b8c-2716-44ea-b07c-ac1c319d3e18");
    private static readonly Guid TappableRadius3PotionItemId = Guid.Parse("79a0bc61-84e6-4c77-ba12-df0bad32a06f");
    private static readonly Guid Eating1PotionItemId = Guid.Parse("75a749d3-f6a0-4f54-a785-9099403ea7e9");
    private static readonly Guid CollectingMobXp3PotionItemId = Guid.Parse("93268ee9-699a-48e9-9bf5-06e9e7a34646");
    private const string UndyingEvokerMiniFigProductId = "1102200015";
    private const string SeekingDolphinMiniFigProductId = "1102246031";
    private const string SeekingWolfMiniFigProductId = "1102210221";
    private const string EatingMiniFigProductId = "1102210222";
    private const string MaxHealthMiniFigProductId = "1102245998";

    [Test]
    public async Task Products_GetProductInfo_ScannedBoostMini_ReturnsProductInfo(CancellationToken cancellationToken)
    {
        var boostBytes = new byte[24];
        boostBytes[0] = 2;
        boostBytes[1] = 0;
        BinaryPrimitives.WriteUInt32BigEndian(boostBytes.AsSpan(2, 4), uint.Parse(UndyingEvokerMiniFigProductId));
        BinaryPrimitives.WriteInt64BigEndian(boostBytes.AsSpan(12, 8), 9876543210L);

        var b64 = Convert.ToBase64String(boostBytes).TrimEnd('=');
        var url = "pid.mattel/" + b64;
        var recordBytes = new byte[url.Length + 1];
        recordBytes[0] = 1;
        Encoding.UTF8.GetBytes(url, recordBytes.AsSpan(1));

        var byteNumbers = string.Join(",", recordBytes);
        var payload = $$"""
            {
                "NfcChip": {
                    "Data": [
                        [ {{byteNumbers}} ]
                    ]
                }
            }
            """;

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        using var response = await client.PostAsync(
            "/1/api/v1.1/products/getProductInfo",
            new StringContent(payload, Encoding.UTF8, "application/json"),
            cancellationToken);

        await Assert.That(response).IsOk();

        var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        await Assert.That(json).IsNotNull();

        var result = (json!["result"] ?? json["Result"]) as JsonObject;
        await Assert.That(result).IsNotNull();

        var id = (result!["id"] ?? result["Id"])?.GetValue<string>();
        await Assert.That(id).IsEqualTo(UndyingEvokerMiniFigProductId);

        var uniqueId = (result["uniqueId"] ?? result["UniqueId"])?.GetValue<string>();
        await Assert.That(uniqueId).IsEqualTo("9876543210");

        var type = (result["type"] ?? result["Type"])?.GetValue<string>();
        await Assert.That(type).IsEqualTo("NfcMiniFig");
    }

    [Test, NotInParallel(["boosts", "profile"])]
    public async Task Boosts_ActivateMiniFig_ActivatesMiniFigBoost(CancellationToken cancellationToken)
    {
        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        var miniFigTagId = "tag-" + Guid.NewGuid().ToString("N")[..8];

        using var activateResponse = await client.PostAsync(
            $"/1/api/v1.1/boosts/minifigs/{UndyingEvokerMiniFigProductId}/{miniFigTagId}/activate",
            null,
            cancellationToken);

        await Assert.That(activateResponse).IsOk();

        using var boostsResponse = await client.GetAsync("/1/api/v1.1/boosts", cancellationToken);
        await Assert.That(boostsResponse).IsOk();

        var json = await boostsResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        await Assert.That(json).IsNotNull();

        var result = (json!["result"] ?? json["Result"]) as JsonObject;
        await Assert.That(result).IsNotNull();

        var miniFigs = (result!["miniFigs"] ?? result["MiniFigs"]) as JsonArray;
        await Assert.That(miniFigs).IsNotNull();

        var activeFound = false;
        foreach (var miniNode in miniFigs!)
        {
            if (miniNode is JsonObject miniObj)
            {
                var id = (miniObj["productId"] ?? miniObj["ProductId"])?.GetValue<string>();
                if (string.Equals(id, UndyingEvokerMiniFigProductId, StringComparison.OrdinalIgnoreCase))
                {
                    activeFound = true;
                    break;
                }
            }
        }

        await Assert.That(activeFound).IsTrue();
    }

    [Test, NotInParallel(["boosts", "profile"])]
    public async Task Boosts_Potion_ActivateAndDeactivate_UpdatesActiveBoosts(CancellationToken cancellationToken)
    {
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var existingPotion = await earthDb.StackableItems
                .FirstOrDefaultAsync(i => i.ProfileId == _fixture.ProfileId && i.ItemId == AdventureXpPotionItemId, cancellationToken);

            if (existingPotion is not null)
            {
                existingPotion.Count += 2;
            }
            else
            {
                earthDb.StackableItems.Add(new StackableItemEF(_fixture.ProfileId, AdventureXpPotionItemId, 2));
            }

            if (!await earthDb.JournalEntries.AnyAsync(j => j.ProfileId == _fixture.ProfileId && j.ItemId == AdventureXpPotionItemId, cancellationToken))
            {
                var now = DateTimeOffset.UtcNow;
                earthDb.JournalEntries.Add(new Solace.Db.Earth.Models.Player.ItemJournalEntryEF
                {
                    ProfileId = _fixture.ProfileId,
                    ItemId = AdventureXpPotionItemId,
                    FirstSeen = now,
                    LastSeen = now,
                    AmountCollected = 2
                });
            }

            await earthDb.SaveChangesAsync(cancellationToken);
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        using var activateResponse = await client.PostAsync(
            $"/1/api/v1.1/boosts/potions/{AdventureXpPotionItemId}/activate",
            null,
            cancellationToken);

        await Assert.That(activateResponse).IsOk();

        using var boostsResponse = await client.GetAsync("/1/api/v1.1/boosts", cancellationToken);
        await Assert.That(boostsResponse).IsOk();

        var json = await boostsResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        var result = (json!["result"] ?? json["Result"]) as JsonObject;
        await Assert.That(result).IsNotNull();

        var potions = (result!["potions"] ?? result["Potions"]) as JsonArray;
        await Assert.That(potions).IsNotNull();

        string? boostInstanceId = null;
        foreach (var potionNode in potions!)
        {
            if (potionNode is JsonObject potionObj)
            {
                var itemId = (potionObj["itemId"] ?? potionObj["ItemId"])?.GetValue<string>();
                if (string.Equals(itemId, AdventureXpPotionItemId.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    boostInstanceId = (potionObj["instanceId"] ?? potionObj["InstanceId"])?.GetValue<string>();
                    break;
                }
            }
        }

        await Assert.That(boostInstanceId).IsNotNull();

        using var deactivateResponse = await client.DeleteAsync($"/1/api/v1.1/boosts/{boostInstanceId}", cancellationToken);
        await Assert.That(deactivateResponse).IsOk();

        using var boostsAfterResponse = await client.GetAsync("/1/api/v1.1/boosts", cancellationToken);
        await Assert.That(boostsAfterResponse).IsOk();

        var jsonAfter = await boostsAfterResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        var resultAfter = (jsonAfter!["result"] ?? jsonAfter["Result"]) as JsonObject;
        var potionsAfter = (resultAfter!["potions"] ?? resultAfter["Potions"]) as JsonArray;

        var stillActive = false;
        foreach (var potionNode in potionsAfter!)
        {
            if (potionNode is JsonObject potionObj)
            {
                var instId = (potionObj["instanceId"] ?? potionObj["InstanceId"])?.GetValue<string>();
                if (string.Equals(instId, boostInstanceId, StringComparison.OrdinalIgnoreCase))
                {
                    stillActive = true;
                    break;
                }
            }
        }

        await Assert.That(stillActive).IsFalse();
    }

    [Test]
    public async Task Boosts_ActivatePotion_InvalidItem_ReturnsBadRequest(CancellationToken cancellationToken)
    {
        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        var randomId = Guid.NewGuid();

        using var response = await client.PostAsync($"/1/api/v1.1/boosts/potions/{randomId}/activate", null, cancellationToken);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test, NotInParallel(["boosts", "profile"])]
    public async Task Boosts_Potion_ExpiresAndIsPrunedAfterDuration(CancellationToken cancellationToken)
    {
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var profile = await earthDb.Profiles.FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken);
            profile.Health = 20;

            var existingPotion = await earthDb.StackableItems
                .FirstOrDefaultAsync(i => i.ProfileId == _fixture.ProfileId && i.ItemId == MaxHealthPotionItemId, cancellationToken);

            if (existingPotion is not null)
            {
                existingPotion.Count += 1;
            }
            else
            {
                earthDb.StackableItems.Add(new StackableItemEF(_fixture.ProfileId, MaxHealthPotionItemId, 1));
            }

            await earthDb.SaveChangesAsync(cancellationToken);
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        using var activateResponse = await client.PostAsync(
            $"/1/api/v1.1/boosts/potions/{MaxHealthPotionItemId}/activate",
            null,
            cancellationToken);
        await Assert.That(activateResponse).IsOk();

        using var boostsResponse = await client.GetAsync("/1/api/v1.1/boosts", cancellationToken);
        await Assert.That(boostsResponse).IsOk();

        var json = await boostsResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        var result = (json!["result"] ?? json["Result"]) as JsonObject;
        var potions = (result!["potions"] ?? result["Potions"]) as JsonArray;

        string? boostInstanceId = null;
        foreach (var potionNode in potions!)
        {
            if (potionNode is JsonObject potionObj)
            {
                var itemId = (potionObj["itemId"] ?? potionObj["ItemId"])?.GetValue<string>();
                if (string.Equals(itemId, MaxHealthPotionItemId.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    boostInstanceId = (potionObj["instanceId"] ?? potionObj["InstanceId"])?.GetValue<string>();
                    break;
                }
            }
        }

        await Assert.That(boostInstanceId).IsNotNull();

        // While active (+10% max health), 20 health is < 100% of boosted max health (22)
        using var profileBeforeResponse = await client.GetAsync($"/1/api/v1.1/player/profile/{_fixture.ProfileId}", cancellationToken);
        await Assert.That(profileBeforeResponse).IsOk();
        var profileBeforeJson = await profileBeforeResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        var profileBeforeResult = (profileBeforeJson!["result"] ?? profileBeforeJson["Result"]) as JsonObject;
        var healthPctBefore = (profileBeforeResult!["healthPercentage"] ?? profileBeforeResult["HealthPercentage"])!.GetValue<float>();
        await Assert.That(healthPctBefore).IsLessThan(100.0f);

        // MaxHealthPotionItemId lasts 10 minutes; advancing 15 minutes should prune it and restore base max health
        SetTimeOffset(client, TimeSpan.FromMinutes(15));

        using var boostsAfterResponse = await client.GetAsync("/1/api/v1.1/boosts", cancellationToken);
        await Assert.That(boostsAfterResponse).IsOk();

        var jsonAfter = await boostsAfterResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        var resultAfter = (jsonAfter!["result"] ?? jsonAfter["Result"]) as JsonObject;
        var potionsAfter = (resultAfter!["potions"] ?? resultAfter["Potions"]) as JsonArray;

        var stillActive = false;
        foreach (var potionNode in potionsAfter!)
        {
            if (potionNode is JsonObject potionObj)
            {
                var instId = (potionObj["instanceId"] ?? potionObj["InstanceId"])?.GetValue<string>();
                if (string.Equals(instId, boostInstanceId, StringComparison.OrdinalIgnoreCase))
                {
                    stillActive = true;
                    break;
                }
            }
        }

        await Assert.That(stillActive).IsFalse();

        using var profileAfterResponse = await client.GetAsync($"/1/api/v1.1/player/profile/{_fixture.ProfileId}", cancellationToken);
        await Assert.That(profileAfterResponse).IsOk();
        var profileAfterJson = await profileAfterResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        var profileAfterResult = (profileAfterJson!["result"] ?? profileAfterJson["Result"]) as JsonObject;
        var healthPctAfter = (profileAfterResult!["healthPercentage"] ?? profileAfterResult["HealthPercentage"])!.GetValue<float>();
        await Assert.That(healthPctAfter).IsEqualTo(100.0f);
    }

    [Test, NotInParallel(["boosts", "profile"])]
    public async Task Boosts_Potion_SameType_ExtendsSameLevel_OverwritesLower_RejectsLowerOverHigher(CancellationToken cancellationToken)
    {
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var boosts = await earthDb.Boosts.FirstAsync(b => b.Id == _fixture.ProfileId, cancellationToken);
            boosts.ActiveBoosts = new BoostsEF.ActiveBoost?[5];
            boosts.ActiveMiniFigs = new BoostsEF.ActiveMiniFig?[5];

            await UpsertStackableItemAsync(earthDb, TappableRadius2PotionItemId, 3, cancellationToken);
            await UpsertStackableItemAsync(earthDb, TappableRadius3PotionItemId, 1, cancellationToken);

            await earthDb.SaveChangesAsync(cancellationToken);
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        // 1. Activate Tappable Radius 2 (15m, +53m -> 123m)
        using (var resp = await client.PostAsync($"/1/api/v1.1/boosts/potions/{TappableRadius2PotionItemId}/activate", null, cancellationToken))
        {
            await Assert.That(resp).IsOk();
        }

        var boosts1 = await GetBoostsResultAsync(client, cancellationToken);
        var activePotions1 = GetNonNullObjects(boosts1, "potions", "Potions");
        await Assert.That(activePotions1.Count).IsEqualTo(1);
        var tr2InstanceId = GetStringProperty(activePotions1[0], "instanceId", "InstanceId");
        var tr2Expiration1 = DateTimeOffset.Parse(GetStringProperty(activePotions1[0], "expiration", "Expiration")!, CultureInfo.InvariantCulture);
        var status1 = (boosts1["statusEffects"] ?? boosts1["StatusEffects"]) as JsonObject;
        await Assert.That((status1!["tappableInteractionRadius"] ?? status1["TappableInteractionRadius"])!.GetValue<int>()).IsEqualTo(123);

        // 2. Activate Tappable Radius 2 again -> extends same slot (same instanceId, +15m)
        using (var resp = await client.PostAsync($"/1/api/v1.1/boosts/potions/{TappableRadius2PotionItemId}/activate", null, cancellationToken))
        {
            await Assert.That(resp).IsOk();
        }

        var boosts2 = await GetBoostsResultAsync(client, cancellationToken);
        var activePotions2 = GetNonNullObjects(boosts2, "potions", "Potions");
        await Assert.That(activePotions2.Count).IsEqualTo(1);
        await Assert.That(GetStringProperty(activePotions2[0], "instanceId", "InstanceId")).IsEqualTo(tr2InstanceId);
        var tr2Expiration2 = DateTimeOffset.Parse(GetStringProperty(activePotions2[0], "expiration", "Expiration")!, CultureInfo.InvariantCulture);
        await Assert.That(tr2Expiration2 - tr2Expiration1).IsEqualTo(TimeSpan.FromMinutes(15));

        // 3. Activate Tappable Radius 3 (30m, +70m -> 140m) -> overwrites TR2 in the same slot
        using (var resp = await client.PostAsync($"/1/api/v1.1/boosts/potions/{TappableRadius3PotionItemId}/activate", null, cancellationToken))
        {
            await Assert.That(resp).IsOk();
        }

        var boosts3 = await GetBoostsResultAsync(client, cancellationToken);
        var activePotions3 = GetNonNullObjects(boosts3, "potions", "Potions");
        await Assert.That(activePotions3.Count).IsEqualTo(1);
        var tr3InstanceId = GetStringProperty(activePotions3[0], "instanceId", "InstanceId");
        await Assert.That(GetStringProperty(activePotions3[0], "itemId", "ItemId")).IsEqualTo(TappableRadius3PotionItemId.ToString());
        await Assert.That(tr3InstanceId).IsNotEqualTo(tr2InstanceId);
        var status3 = (boosts3["statusEffects"] ?? boosts3["StatusEffects"]) as JsonObject;
        await Assert.That((status3!["tappableInteractionRadius"] ?? status3["TappableInteractionRadius"])!.GetValue<int>()).IsEqualTo(140);

        // 4. Try to activate Tappable Radius 2 while TR3 is active -> rejected (TR3 stays, TR2 not consumed)
        int tr2CountBefore;
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            tr2CountBefore = (await earthDb.StackableItems.AsNoTracking()
                .FirstAsync(i => i.ProfileId == _fixture.ProfileId && i.ItemId == TappableRadius2PotionItemId, cancellationToken)).Count;
        }

        using (var resp = await client.PostAsync($"/1/api/v1.1/boosts/potions/{TappableRadius2PotionItemId}/activate", null, cancellationToken))
        {
            await Assert.That(resp).IsOk();
        }

        var boosts4 = await GetBoostsResultAsync(client, cancellationToken);
        var activePotions4 = GetNonNullObjects(boosts4, "potions", "Potions");
        await Assert.That(activePotions4.Count).IsEqualTo(1);
        await Assert.That(GetStringProperty(activePotions4[0], "instanceId", "InstanceId")).IsEqualTo(tr3InstanceId);

        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var tr2CountAfter = (await earthDb.StackableItems.AsNoTracking()
                .FirstAsync(i => i.ProfileId == _fixture.ProfileId && i.ItemId == TappableRadius2PotionItemId, cancellationToken)).Count;
            await Assert.That(tr2CountAfter).IsEqualTo(tr2CountBefore);
        }

        // Cleanup
        using var deactivateResp = await client.DeleteAsync($"/1/api/v1.1/boosts/{tr3InstanceId}", cancellationToken);
        await Assert.That(deactivateResp).IsOk();
    }

    [Test, NotInParallel(["boosts", "profile"])]
    public async Task Boosts_MiniFig_PerInstanceCooldown_ExtendsSameBoostType_AndDeactivates(CancellationToken cancellationToken)
    {
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var boosts = await earthDb.Boosts.FirstAsync(b => b.Id == _fixture.ProfileId, cancellationToken);
            boosts.ActiveBoosts = new BoostsEF.ActiveBoost?[5];
            boosts.ActiveMiniFigs = new BoostsEF.ActiveMiniFig?[5];
            boosts.MiniFigRecords = [with(StringComparer.Ordinal)];
            await earthDb.SaveChangesAsync(cancellationToken);
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        var tagA = "inst-a-" + Guid.NewGuid().ToString("N")[..8];
        var tagB = "inst-b-" + Guid.NewGuid().ToString("N")[..8];

        int xpBefore;
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            xpBefore = (await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken)).Experience;
        }

        // 1. Scan Seeking Dolphin (tappable_radius lvl 1, 10m, +35m -> 105m) with instance tagA
        using (var resp = await client.PostAsync($"/1/api/v1.1/boosts/minifigs/{SeekingDolphinMiniFigProductId}/{tagA}/activate", null, cancellationToken))
        {
            await Assert.That(resp).IsOk();
            var activateJson = await resp.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            var activateResult = (activateJson!["result"] ?? activateJson["Result"]) as JsonObject;
            await Assert.That(activateResult).IsNotNull();
            var rewardsObj = (activateResult!["rewards"] ?? activateResult["Rewards"]) as JsonObject;
            await Assert.That(rewardsObj).IsNotNull();
            await Assert.That((rewardsObj!["experiencePoints"] ?? rewardsObj["ExperiencePoints"])!.GetValue<int>()).IsEqualTo(100);
        }

        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var xpAfterFirstScan = (await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken)).Experience;
            await Assert.That(xpAfterFirstScan).IsEqualTo(xpBefore + 100);
        }

        var boosts1 = await GetBoostsResultAsync(client, cancellationToken);
        var activeMinis1 = GetNonNullObjects(boosts1, "miniFigs", "MiniFigs");
        await Assert.That(activeMinis1.Count).IsEqualTo(1);
        var miniInstanceId = GetStringProperty(activeMinis1[0], "instanceId", "InstanceId");
        var expiration1 = DateTimeOffset.Parse(GetStringProperty(activeMinis1[0], "expiration", "Expiration")!, CultureInfo.InvariantCulture);

        var status1 = (boosts1["statusEffects"] ?? boosts1["StatusEffects"]) as JsonObject;
        await Assert.That((status1!["tappableInteractionRadius"] ?? status1["TappableInteractionRadius"])!.GetValue<int>()).IsEqualTo(105);

        // Verify miniFigRecords contains lastActivated + nextActivation (~18h)
        var recordsRoot = (boosts1["miniFigRecords"] ?? boosts1["MiniFigRecords"]) as JsonObject;
        await Assert.That(recordsRoot).IsNotNull();
        var dolphinRecords = (recordsRoot![SeekingDolphinMiniFigProductId]?["records"] ?? recordsRoot[SeekingDolphinMiniFigProductId]?["Records"]) as JsonObject;
        await Assert.That(dolphinRecords).IsNotNull();
        var tagARecord = dolphinRecords![tagA] as JsonObject;
        await Assert.That(tagARecord).IsNotNull();
        var lastActivated = DateTimeOffset.Parse(GetStringProperty(tagARecord!, "lastActivated", "LastActivated")!, CultureInfo.InvariantCulture);
        var nextActivation = DateTimeOffset.Parse(GetStringProperty(tagARecord!, "nextActivation", "NextActivation")!, CultureInfo.InvariantCulture);
        await Assert.That(nextActivation - lastActivated).IsEqualTo(TimeSpan.FromHours(24));

        // 2. Re-scan same instance tagA immediately -> blocked by 18h cooldown (expiration unchanged)
        using (var resp = await client.PostAsync($"/1/api/v1.1/boosts/minifigs/{SeekingDolphinMiniFigProductId}/{tagA}/activate", null, cancellationToken))
        {
            await Assert.That(resp).IsOk();
        }

        var boosts2 = await GetBoostsResultAsync(client, cancellationToken);
        var activeMinis2 = GetNonNullObjects(boosts2, "miniFigs", "MiniFigs");
        await Assert.That(activeMinis2.Count).IsEqualTo(1);
        var expiration2 = DateTimeOffset.Parse(GetStringProperty(activeMinis2[0], "expiration", "Expiration")!, CultureInfo.InvariantCulture);
        await Assert.That(expiration2).IsEqualTo(expiration1);

        // 3. Scan a different instance tagB of another tappable_radius mini (Seeking Wolf) -> extends existing slot (+10m), still 1 slot
        using (var resp = await client.PostAsync($"/1/api/v1.1/boosts/minifigs/{SeekingWolfMiniFigProductId}/{tagB}/activate", null, cancellationToken))
        {
            await Assert.That(resp).IsOk();
        }

        var boosts3 = await GetBoostsResultAsync(client, cancellationToken);
        var activeMinis3 = GetNonNullObjects(boosts3, "miniFigs", "MiniFigs");
        await Assert.That(activeMinis3.Count).IsEqualTo(1);
        await Assert.That(GetStringProperty(activeMinis3[0], "instanceId", "InstanceId")).IsEqualTo(miniInstanceId);
        var expiration3 = DateTimeOffset.Parse(GetStringProperty(activeMinis3[0], "expiration", "Expiration")!, CultureInfo.InvariantCulture);
        await Assert.That(expiration3 - expiration1).IsEqualTo(TimeSpan.FromMinutes(10));

        // 4. Simulate 25h passing -> old boost expired and tagA 24h cooldown expired, so tagA can be scanned again
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var boosts = await earthDb.Boosts.FirstAsync(b => b.Id == _fixture.ProfileId, cancellationToken);
            var shift = TimeSpan.FromHours(25);
            for (var i = 0; i < boosts.ActiveMiniFigs.Length; i++)
            {
                if (boosts.ActiveMiniFigs[i] is { } active)
                {
                    boosts.ActiveMiniFigs[i] = active with { StartTime = active.StartTime - shift };
                }
            }

            foreach (var productRecords in boosts.MiniFigRecords.Values)
            {
                foreach (var key in productRecords.Keys.ToList())
                {
                    var rec = productRecords[key];
                    productRecords[key] = new BoostsEF.MiniFigRecord(rec.LastActivated - shift, rec.NextActivation - shift);
                }
            }

            await earthDb.SaveChangesAsync(cancellationToken);
        }

        int xpBeforeRescan;
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            xpBeforeRescan = (await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken)).Experience;
        }

        using (var resp = await client.PostAsync($"/1/api/v1.1/boosts/minifigs/{SeekingDolphinMiniFigProductId}/{tagA}/activate", null, cancellationToken))
        {
            await Assert.That(resp).IsOk();
            var activateJson = await resp.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            var activateResult = (activateJson!["result"] ?? activateJson["Result"]) as JsonObject;
            await Assert.That(activateResult).IsNotNull();
            await Assert.That(activateResult!["rewards"] ?? activateResult["Rewards"]).IsNull();
        }

        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var xpAfterRescan = (await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken)).Experience;
            await Assert.That(xpAfterRescan).IsEqualTo(xpBeforeRescan);
        }

        var boosts4 = await GetBoostsResultAsync(client, cancellationToken);
        var activeMinis4 = GetNonNullObjects(boosts4, "miniFigs", "MiniFigs");
        await Assert.That(activeMinis4.Count).IsEqualTo(1);
        var newMiniInstanceId = GetStringProperty(activeMinis4[0], "instanceId", "InstanceId");
        await Assert.That(newMiniInstanceId).IsNotEqualTo(miniInstanceId);

        // 5. Deactivate active minifig boost -> removed from miniFigs
        using (var deactivateResp = await client.DeleteAsync($"/1/api/v1.1/boosts/{newMiniInstanceId}", cancellationToken))
        {
            await Assert.That(deactivateResp).IsOk();
        }

        var boosts5 = await GetBoostsResultAsync(client, cancellationToken);
        var activeMinis5 = GetNonNullObjects(boosts5, "miniFigs", "MiniFigs");
        await Assert.That(activeMinis5.Count).IsEqualTo(0);
    }

    [Test, NotInParallel(["boosts", "profile"])]
    public async Task Boosts_Effects_EatingBoost_IncreasesFoodHealing(CancellationToken cancellationToken)
    {
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var boosts = await earthDb.Boosts.FirstAsync(b => b.Id == _fixture.ProfileId, cancellationToken);
            boosts.ActiveBoosts = new BoostsEF.ActiveBoost?[5];
            boosts.ActiveMiniFigs = new BoostsEF.ActiveMiniFig?[5];
            boosts.MiniFigRecords = [with(StringComparer.Ordinal)];

            await earthDb.Profiles
                .Where(p => p.Id == _fixture.ProfileId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Health, 10), cancellationToken);

            await UpsertStackableItemAsync(earthDb, AppleItemId, 3, cancellationToken);
            await UpsertStackableItemAsync(earthDb, Eating1PotionItemId, 1, cancellationToken);
            await earthDb.SaveChangesAsync(cancellationToken);
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        try
        {
            // 1. Without boost: Apple heals 2 (10 -> 12)
            using (var resp = await client.PostAsync($"/1/api/v1.1/inventory/survival/{AppleItemId}/consume", null, cancellationToken))
            {
                await Assert.That(resp).IsOk();
            }

            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var health = (await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken)).Health;
                await Assert.That(health).IsEqualTo(12);
            }

            // 2. With Eating lvl 1 potion (+50%): Apple heals 3 (12 -> 15)
            using (var resp = await client.PostAsync($"/1/api/v1.1/boosts/potions/{Eating1PotionItemId}/activate", null, cancellationToken))
            {
                await Assert.That(resp).IsOk();
            }

            var boostsAfterPotion = await GetBoostsResultAsync(client, cancellationToken);
            var activePotions = GetNonNullObjects(boostsAfterPotion, "potions", "Potions");
            await Assert.That(activePotions.Count).IsEqualTo(1);
            var potionInstanceId = GetStringProperty(activePotions[0], "instanceId", "InstanceId");

            using (var resp = await client.PostAsync($"/1/api/v1.1/inventory/survival/{AppleItemId}/consume", null, cancellationToken))
            {
                await Assert.That(resp).IsOk();
            }

            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var health = (await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken)).Health;
                await Assert.That(health).IsEqualTo(15);
            }

            // Deactivate potion and test Eating minifig (+50%): Apple heals 3 (15 -> 18)
            using (var resp = await client.DeleteAsync($"/1/api/v1.1/boosts/{potionInstanceId}", cancellationToken))
            {
                await Assert.That(resp).IsOk();
            }

            var miniTagId = "eat-" + Guid.NewGuid().ToString("N")[..8];
            using (var resp = await client.PostAsync($"/1/api/v1.1/boosts/minifigs/{EatingMiniFigProductId}/{miniTagId}/activate", null, cancellationToken))
            {
                await Assert.That(resp).IsOk();
            }

            using (var resp = await client.PostAsync($"/1/api/v1.1/inventory/survival/{AppleItemId}/consume", null, cancellationToken))
            {
                await Assert.That(resp).IsOk();
            }

            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var health = (await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken)).Health;
                await Assert.That(health).IsEqualTo(18);
            }
        }
        finally
        {
            await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
            var boosts = await earthDb.Boosts.FirstAsync(b => b.Id == _fixture.ProfileId, cancellationToken);
            boosts.ActiveBoosts = new BoostsEF.ActiveBoost?[5];
            boosts.ActiveMiniFigs = new BoostsEF.ActiveMiniFig?[5];
            await earthDb.SaveChangesAsync(cancellationToken);
        }
    }

    [Test, NotInParallel(["boosts", "profile"])]
    public async Task Boosts_Effects_MaxHealthBoost_AllowsHealingAboveBaseMaxAndClampsOnDeactivate(CancellationToken cancellationToken)
    {
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var boosts = await earthDb.Boosts.FirstAsync(b => b.Id == _fixture.ProfileId, cancellationToken);
            boosts.ActiveBoosts = new BoostsEF.ActiveBoost?[5];
            boosts.ActiveMiniFigs = new BoostsEF.ActiveMiniFig?[5];
            boosts.MiniFigRecords = [with(StringComparer.Ordinal)];

            await earthDb.Profiles
                .Where(p => p.Id == _fixture.ProfileId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Health, 19), cancellationToken);

            await UpsertStackableItemAsync(earthDb, StoreBreadItemId, 2, cancellationToken);
            await UpsertStackableItemAsync(earthDb, MaxHealthPotionItemId, 1, cancellationToken);
            await earthDb.SaveChangesAsync(cancellationToken);
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        try
        {
            // 1. Activate MaxHealth lvl 1 potion (+10% -> max health 22), consume Bread (+6) -> clamps to 22
            using (var resp = await client.PostAsync($"/1/api/v1.1/boosts/potions/{MaxHealthPotionItemId}/activate", null, cancellationToken))
            {
                await Assert.That(resp).IsOk();
            }

            var boosts1 = await GetBoostsResultAsync(client, cancellationToken);
            var potionInstanceId = GetStringProperty(GetNonNullObjects(boosts1, "potions", "Potions")[0], "instanceId", "InstanceId");

            using (var resp = await client.PostAsync($"/1/api/v1.1/inventory/survival/{StoreBreadItemId}/consume", null, cancellationToken))
            {
                await Assert.That(resp).IsOk();
            }

            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var health = (await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken)).Health;
                await Assert.That(health).IsEqualTo(22);
            }

            // Deactivate potion -> health clamps back to 20
            using (var resp = await client.DeleteAsync($"/1/api/v1.1/boosts/{potionInstanceId}", cancellationToken))
            {
                await Assert.That(resp).IsOk();
            }

            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var health = (await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken)).Health;
                await Assert.That(health).IsEqualTo(20);
            }

            // 2. Activate MaxHealth minifig (+10% -> max health 22), consume Bread (+6) -> clamps to 22
            var miniTagId = "hp-" + Guid.NewGuid().ToString("N")[..8];
            using (var resp = await client.PostAsync($"/1/api/v1.1/boosts/minifigs/{MaxHealthMiniFigProductId}/{miniTagId}/activate", null, cancellationToken))
            {
                await Assert.That(resp).IsOk();
            }

            var boosts2 = await GetBoostsResultAsync(client, cancellationToken);
            var miniInstanceId = GetStringProperty(GetNonNullObjects(boosts2, "miniFigs", "MiniFigs")[0], "instanceId", "InstanceId");

            using (var resp = await client.PostAsync($"/1/api/v1.1/inventory/survival/{StoreBreadItemId}/consume", null, cancellationToken))
            {
                await Assert.That(resp).IsOk();
            }

            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var health = (await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken)).Health;
                await Assert.That(health).IsEqualTo(22);
            }

            // Deactivate minifig -> health clamps back to 20
            using (var resp = await client.DeleteAsync($"/1/api/v1.1/boosts/{miniInstanceId}", cancellationToken))
            {
                await Assert.That(resp).IsOk();
            }

            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var health = (await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken)).Health;
                await Assert.That(health).IsEqualTo(20);
            }
        }
        finally
        {
            await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
            var boosts = await earthDb.Boosts.FirstAsync(b => b.Id == _fixture.ProfileId, cancellationToken);
            boosts.ActiveBoosts = new BoostsEF.ActiveBoost?[5];
            boosts.ActiveMiniFigs = new BoostsEF.ActiveMiniFig?[5];
            await earthDb.SaveChangesAsync(cancellationToken);
        }
    }

    [Test, NotInParallel(["boosts", "profile"])]
    public async Task Boosts_Effects_ItemXpBoost_IncreasesTappableExperiencePoints(CancellationToken cancellationToken)
    {
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var boosts = await earthDb.Boosts.FirstAsync(b => b.Id == _fixture.ProfileId, cancellationToken);
            boosts.ActiveBoosts = new BoostsEF.ActiveBoost?[5];
            boosts.ActiveMiniFigs = new BoostsEF.ActiveMiniFig?[5];
            await UpsertStackableItemAsync(earthDb, CollectingMobXp3PotionItemId, 1, cancellationToken);
            await earthDb.SaveChangesAsync(cancellationToken);
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        // Build itemId -> base tappable XP lookup from catalogv3
        var itemTappableXp = new Dictionary<Guid, int>();
        using (var catalogResp = await client.GetAsync("/1/api/v1.1/inventory/catalogv3", cancellationToken))
        {
            await Assert.That(catalogResp).IsOk();
            var catalogJson = await catalogResp.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            var catalogResult = (catalogJson!["result"] ?? catalogJson["Result"]) as JsonObject;
            var catalogItems = (catalogResult!["items"] ?? catalogResult["Items"]) as JsonArray;
            foreach (var itemNode in catalogItems!)
            {
                if (itemNode is JsonObject itemObj)
                {
                    var idStr = GetStringProperty(itemObj, "id", "Id");
                    var xpNode = itemObj["experience"] ?? itemObj["Experience"];
                    if (idStr is not null && Guid.TryParse(idStr, out var itemGuid) && xpNode is not null)
                    {
                        itemTappableXp[itemGuid] = xpNode.GetValue<int>();
                    }
                }
            }
        }

        // Cow, pig, and sheep tappables only drop items covered by CollectingMobXp3PotionItemId (+100% XP)
        var mobTappables = await FindActiveTappablesAsync(
            client,
            53.0,
            17.0,
            requiredCount: 2,
            cancellationToken,
            icon => icon is "genoa:cow_tappable_map" or "genoa:pig_tappable_map" or "genoa:sheep_tappable_map");
        await Assert.That(mobTappables.Count).IsGreaterThanOrEqualTo(2);

        try
        {
            // 1. Without boost: awarded XP equals base tappable XP
            var (baseAwardedXp, baseExpectedXp) = await RedeemAndComputeXpAsync(client, mobTappables[0], itemTappableXp, cancellationToken);
            await Assert.That(baseExpectedXp).IsGreaterThan(0);
            await Assert.That(baseAwardedXp).IsEqualTo(baseExpectedXp);

            // 2. With Collecting Mob XP lvl 3 potion (+100%): awarded XP is doubled
            using (var activateResp = await client.PostAsync($"/1/api/v1.1/boosts/potions/{CollectingMobXp3PotionItemId}/activate", null, cancellationToken))
            {
                await Assert.That(activateResp).IsOk();
            }

            var (boostedAwardedXp, boostedBaseXp) = await RedeemAndComputeXpAsync(client, mobTappables[1], itemTappableXp, cancellationToken);
            await Assert.That(boostedBaseXp).IsGreaterThan(0);
            await Assert.That(boostedAwardedXp).IsEqualTo(boostedBaseXp * 2);
        }
        finally
        {
            await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
            var boosts = await earthDb.Boosts.FirstAsync(b => b.Id == _fixture.ProfileId, cancellationToken);
            boosts.ActiveBoosts = new BoostsEF.ActiveBoost?[5];
            boosts.ActiveMiniFigs = new BoostsEF.ActiveMiniFig?[5];
            await earthDb.SaveChangesAsync(cancellationToken);
        }
    }

    private static async Task<(int AwardedXp, int ExpectedBaseXp)> RedeemAndComputeXpAsync(
        HttpClient client,
        TestTappableLocation tappable,
        Dictionary<Guid, int> itemTappableXp,
        CancellationToken cancellationToken)
    {
        using var resp = await PostRedeemTappableAsync(client, tappable.Id, tappable.TileId, tappable.Lat, tappable.Lon, cancellationToken);
        await Assert.That(resp).IsOk();

        var json = await resp.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        var result = (json!["result"] ?? json["Result"]) as JsonObject;
        var token = (result!["token"] ?? result["Token"]) as JsonObject;
        var rewards = (token!["rewards"] ?? token["Rewards"]) as JsonObject;
        await Assert.That(rewards).IsNotNull();

        var awardedXp = (rewards!["experiencePoints"] ?? rewards["ExperiencePoints"])!.GetValue<int>();
        var inventory = (rewards["inventory"] ?? rewards["Inventory"]) as JsonArray;
        await Assert.That(inventory).IsNotNull();

        var expectedBaseXp = 0;
        foreach (var itemNode in inventory!)
        {
            if (itemNode is JsonObject itemObj)
            {
                var itemId = Guid.Parse(GetStringProperty(itemObj, "id", "Id")!);
                var amount = (itemObj["amount"] ?? itemObj["Amount"])!.GetValue<int>();
                expectedBaseXp += itemTappableXp[itemId] * amount;
            }
        }

        return (awardedXp, expectedBaseXp);
    }

    private async Task UpsertStackableItemAsync(EarthDbContext earthDb, Guid itemId, int countToAdd, CancellationToken cancellationToken)
    {
        var existing = await earthDb.StackableItems
            .FirstOrDefaultAsync(i => i.ProfileId == _fixture.ProfileId && i.ItemId == itemId, cancellationToken);

        if (existing is not null)
        {
            existing.Count += countToAdd;
        }
        else
        {
            earthDb.StackableItems.Add(new StackableItemEF(_fixture.ProfileId, itemId, countToAdd));
        }
    }

    private static async Task<JsonObject> GetBoostsResultAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync("/1/api/v1.1/boosts", cancellationToken);
        await Assert.That(response).IsOk();
        var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        await Assert.That(json).IsNotNull();
        var result = (json!["result"] ?? json["Result"]) as JsonObject;
        await Assert.That(result).IsNotNull();
        return result!;
    }

    private static List<JsonObject> GetNonNullObjects(JsonObject parent, string camelName, string pascalName)
    {
        var arr = (parent[camelName] ?? parent[pascalName]) as JsonArray;
        var list = new List<JsonObject>();
        if (arr is not null)
        {
            foreach (var node in arr)
            {
                if (node is JsonObject obj)
                {
                    list.Add(obj);
                }
            }
        }

        return list;
    }

    private static string? GetStringProperty(JsonObject obj, string camelName, string pascalName)
        => (obj[camelName] ?? obj[pascalName])?.GetValue<string>();
}
