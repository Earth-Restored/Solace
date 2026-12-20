using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Playfab.Models.Items;
using Solace.Db.Playfab.Models.Tabs;

namespace Solace.AuthServer.Utils;

internal static partial class DataSeedUtils
{
    private static string ComputePlayfabItemHash(ItemEF item)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        WriteGuid(hash, item.Id);
        WriteNullableGuid(hash, item.FriendlyId);
        WriteBool(hash, item.Purchasable);
        WriteString(hash, item.Title);
        WriteString(hash, item.Description);
        WriteNullableGuid(hash, item.ThumbnailImageId);
        WriteDateTimeOffset(hash, item.CreationDate);
        WriteDateTimeOffset(hash, item.LastModifiedDate);
        WriteDateTimeOffset(hash, item.StartDate);
        WriteString(hash, item.SourceEntityId);
        WriteString(hash, item.CreatorEntityId);

        WriteInt(hash, item.Tags.Count);
        foreach (var tag in item.Tags)
        {
            WriteString(hash, tag);
        }

        WriteInt(hash, item.Keywords.Count);
        foreach (var (key, value) in item.Keywords.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            WriteString(hash, key);
            WriteInt(hash, value.Values.Count);
            foreach (var keyword in value.Values)
            {
                WriteString(hash, keyword);
            }
        }

        WriteStringDictionary(hash, item.TitleTranslations);
        WriteStringDictionary(hash, item.DescriptionTranslations);

        WriteInt(hash, item.ItemReferences.Count);
        foreach (var itemRef in item.ItemReferences)
        {
            WriteGuid(hash, itemRef.Id);
            WriteInt(hash, itemRef.Amount);
        }

        switch (item.Data)
        {
            case BuildplateDataEF buildplate:
                WriteInt(hash, 1);
                WriteGuid(hash, buildplate.BuildplateId);
                WriteInt(hash, buildplate.Cost);
                WriteInt(hash, (int)buildplate.Size);
                WriteInt(hash, buildplate.UnlockLevel);
                WriteInt(hash, (int)buildplate.Rarity);
                WriteString(hash, buildplate.Version.ToString());
                break;
            case InventoryItemDataEF inventory:
                WriteInt(hash, 2);
                WriteGuid(hash, inventory.ItemId);
                WriteInt(hash, inventory.Cost);
                WriteInt(hash, inventory.Amount);
                WriteInt(hash, (int)inventory.Rarity);
                WriteString(hash, inventory.Version.ToString());
                break;
            default:
                WriteInt(hash, 0);
                break;
        }

        return FinishHash(hash);
    }

    private static string ComputePlayfabTabHash(TabEF tab)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        WriteString(hash, tab.TabId);
        WriteString(hash, tab.TabTitle);
        WriteString(hash, tab.TabIcon);

        WriteInt(hash, tab.ScreenLayoutQueries.Count);
        foreach (var layoutQuery in tab.ScreenLayoutQueries)
        {
            WriteInt(hash, (int)layoutQuery.ColumnType);
            WriteGuid(hash, layoutQuery.ComponentId);
            WriteInt(hash, layoutQuery.Queries.Count);
            foreach (var query in layoutQuery.Queries)
            {
                WriteInt(hash, query.TopCount);
                WriteInt(hash, query.ProductIds.Count);
                foreach (var productId in query.ProductIds)
                {
                    WriteGuid(hash, productId);
                }

                WriteInt(hash, query.QueryContentTypes.Count);
                foreach (var contentType in query.QueryContentTypes)
                {
                    WriteInt(hash, (int)contentType);
                }
            }
        }

        return FinishHash(hash);
    }

    private static string ComputeSeasonHash(SeasonEF season)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        WriteGuid(hash, season.Id);
        WriteInt(hash, season.SeasonNumber);
        WriteNullableRewards(hash, season.ExclusiveRewards);

        return FinishHash(hash);
    }

    private static string ComputeChallengeHash(ChallengeDefinitionEF challenge)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        WriteGuid(hash, challenge.Id);
        WriteNullableGuid(hash, challenge.SeasonId);
        WriteInt(hash, (int)challenge.Category);
        WriteInt(hash, (int)challenge.Duration);
        WriteInt(hash, (int)challenge.Type);
        WriteString(hash, challenge.CategoryKey);
        WriteNullableInt(hash, challenge.Rarity.HasValue ? (int)challenge.Rarity.Value : null);
        WriteInt(hash, challenge.Weight);
        WriteBool(hash, challenge.IsEnabled);
        WriteNullableGuid(hash, challenge.ParentId);

        WriteInt(hash, challenge.PrerequisiteIds.Count);
        foreach (var prereqId in challenge.PrerequisiteIds)
        {
            WriteGuid(hash, prereqId);
        }

        WriteInt(hash, (int)challenge.PrerequisiteLogicalCondition);
        WriteInt(hash, challenge.Order);
        WriteInt(hash, challenge.TotalThreshold);
        WriteInt(hash, (int)challenge.ObjectiveType);
        WriteNullableGuid(hash, challenge.ObjectiveTarget);
        WriteString(hash, challenge.ObjectiveMetadata);
        WriteBool(hash, challenge.IsFinalSeasonChallenge);
        WriteNullableRewards(hash, challenge.Rewards);

        return FinishHash(hash);
    }

    private static string ComputeBytesHash(byte[] data)
        => Convert.ToHexStringLower(SHA256.HashData(data));

    private static string ComputeStringHash(string value)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static void WriteNullableRewards(IncrementalHash hash, Db.Earth.Models.Common.Rewards? rewards)
    {
        WriteBool(hash, rewards is not null);
        if (rewards is null)
        {
            return;
        }

        WriteInt(hash, rewards.Rubies);
        WriteInt(hash, rewards.ExperiencePoints);
        WriteNullableInt(hash, rewards.Level);

        WriteInt(hash, rewards.Items.Count);
        foreach (var (itemId, amount) in rewards.Items.OrderBy(entry => entry.Key))
        {
            WriteGuid(hash, itemId);
            WriteInt(hash, amount);
        }

        WriteInt(hash, rewards.Buildplates.Length);
        foreach (var buildplateId in rewards.Buildplates)
        {
            WriteGuid(hash, buildplateId);
        }

        WriteInt(hash, rewards.Challenges.Count);
        foreach (var challenge in rewards.Challenges)
        {
            WriteGuid(hash, challenge.ChallengeId);
            WriteInt(hash, (int)challenge.Rarity);
            WriteNullableGuid(hash, challenge.ChallengeToRemoveId);
        }

        WriteInt(hash, rewards.PersonaItems.Length);
        foreach (var personaItemId in rewards.PersonaItems)
        {
            WriteGuid(hash, personaItemId);
        }
    }

    private static void WriteStringDictionary(IncrementalHash hash, Dictionary<string, string> dictionary)
    {
        WriteInt(hash, dictionary.Count);
        foreach (var (key, value) in dictionary.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            WriteString(hash, key);
            WriteString(hash, value);
        }
    }

    private static void WriteInt(IncrementalHash hash, int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        hash.AppendData(buffer);
    }

    private static void WriteNullableInt(IncrementalHash hash, int? value)
    {
        WriteBool(hash, value.HasValue);
        if (value.HasValue)
        {
            WriteInt(hash, value.Value);
        }
    }

    private static void WriteInt64(IncrementalHash hash, long value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
        hash.AppendData(buffer);
    }

    private static void WriteBool(IncrementalHash hash, bool value)
    {
        ReadOnlySpan<byte> buffer = [value ? (byte)1 : (byte)0];
        hash.AppendData(buffer);
    }

    private static void WriteGuid(IncrementalHash hash, Guid value)
    {
        Span<byte> buffer = stackalloc byte[16];
        value.TryWriteBytes(buffer);
        hash.AppendData(buffer);
    }

    private static void WriteNullableGuid(IncrementalHash hash, Guid? value)
    {
        WriteBool(hash, value.HasValue);
        if (value.HasValue)
        {
            WriteGuid(hash, value.Value);
        }
    }

    // PostgreSQL timestamptz stores microsecond precision (10 ticks = 1 microsecond)
    private static void WriteDateTimeOffset(IncrementalHash hash, DateTimeOffset value)
        => WriteInt64(hash, value.ToUniversalTime().Ticks / 10);

    private static void WriteString(IncrementalHash hash, string? value)
    {
        if (value is null)
        {
            WriteInt(hash, -1);
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(value);
        WriteInt(hash, bytes.Length);
        hash.AppendData(bytes);
    }

    private static string FinishHash(IncrementalHash hash)
        => Convert.ToHexStringLower(hash.GetHashAndReset());
}
