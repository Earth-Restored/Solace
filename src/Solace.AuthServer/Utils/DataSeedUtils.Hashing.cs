using System.Buffers;
using System.Buffers.Binary;
using System.IO.Hashing;
using System.Text;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Playfab.Models.Items;
using Solace.Db.Playfab.Models.Tabs;

namespace Solace.AuthServer.Utils;

internal static partial class DataSeedUtils
{
    [ThreadStatic]
    private static XxHash3? s_hasher;

    private static XxHash3 GetHasher()
    {
        var hasher = s_hasher;
        if (hasher is null)
        {
            hasher = new XxHash3();
            s_hasher = hasher;
        }
        else
        {
            hasher.Reset();
        }

        return hasher;
    }

    private static string ComputePlayfabItemHash(ItemEF item)
    {
        var hash = GetHasher();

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
        if (item.Keywords.Count == 1)
        {
            foreach (var (key, value) in item.Keywords)
            {
                WriteString(hash, key);
                WriteInt(hash, value.Values.Count);
                foreach (var keyword in value.Values)
                {
                    WriteString(hash, keyword);
                }
            }
        }
        else if (item.Keywords.Count > 1)
        {
            var rented = ArrayPool<KeyValuePair<string, KeywordValuesEF>>.Shared.Rent(item.Keywords.Count);
            try
            {
                var i = 0;
                foreach (var entry in item.Keywords)
                {
                    rented[i++] = entry;
                }

                rented.AsSpan(0, i).Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key));
                for (var j = 0; j < i; j++)
                {
                    var (key, value) = rented[j];
                    WriteString(hash, key);
                    WriteInt(hash, value.Values.Count);
                    foreach (var keyword in value.Values)
                    {
                        WriteString(hash, keyword);
                    }
                }
            }
            finally
            {
                ArrayPool<KeyValuePair<string, KeywordValuesEF>>.Shared.Return(rented, clearArray: true);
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
        var hash = GetHasher();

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
        var hash = GetHasher();

        WriteGuid(hash, season.Id);
        WriteInt(hash, season.SeasonNumber);
        WriteNullableRewards(hash, season.ExclusiveRewards);

        return FinishHash(hash);
    }

    private static string ComputeChallengeHash(ChallengeDefinitionEF challenge)
    {
        var hash = GetHasher();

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
    {
        Span<byte> hashBytes = stackalloc byte[8];
        XxHash3.Hash(data, hashBytes);
        return Convert.ToHexStringLower(hashBytes);
    }

    private static string ComputeStringHash(string value)
    {
        Span<byte> hashBytes = stackalloc byte[8];
        var maxByteCount = Encoding.UTF8.GetMaxByteCount(value.Length);
        if (maxByteCount <= 256)
        {
            Span<byte> buffer = stackalloc byte[256];
            var written = Encoding.UTF8.GetBytes(value, buffer);
            XxHash3.Hash(buffer[..written], hashBytes);
        }
        else
        {
            var rented = ArrayPool<byte>.Shared.Rent(maxByteCount);
            try
            {
                var written = Encoding.UTF8.GetBytes(value, rented);
                XxHash3.Hash(rented.AsSpan(0, written), hashBytes);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        return Convert.ToHexStringLower(hashBytes);
    }

    private static void WriteNullableRewards(XxHash3 hash, Db.Earth.Models.Common.Rewards? rewards)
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
        if (rewards.Items.Count == 1)
        {
            foreach (var (itemId, amount) in rewards.Items)
            {
                WriteGuid(hash, itemId);
                WriteInt(hash, amount);
            }
        }
        else if (rewards.Items.Count > 1)
        {
            var rented = ArrayPool<KeyValuePair<Guid, int>>.Shared.Rent(rewards.Items.Count);
            try
            {
                var i = 0;
                foreach (var entry in rewards.Items)
                {
                    rented[i++] = entry;
                }

                rented.AsSpan(0, i).Sort(static (a, b) => a.Key.CompareTo(b.Key));
                for (var j = 0; j < i; j++)
                {
                    WriteGuid(hash, rented[j].Key);
                    WriteInt(hash, rented[j].Value);
                }
            }
            finally
            {
                ArrayPool<KeyValuePair<Guid, int>>.Shared.Return(rented);
            }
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

    private static void WriteStringDictionary(XxHash3 hash, Dictionary<string, string> dictionary)
    {
        WriteInt(hash, dictionary.Count);
        if (dictionary.Count == 0)
        {
            return;
        }

        if (dictionary.Count == 1)
        {
            foreach (var (key, value) in dictionary)
            {
                WriteString(hash, key);
                WriteString(hash, value);
            }

            return;
        }

        var rented = ArrayPool<KeyValuePair<string, string>>.Shared.Rent(dictionary.Count);
        try
        {
            var i = 0;
            foreach (var entry in dictionary)
            {
                rented[i++] = entry;
            }

            rented.AsSpan(0, i).Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key));
            for (var j = 0; j < i; j++)
            {
                WriteString(hash, rented[j].Key);
                WriteString(hash, rented[j].Value);
            }
        }
        finally
        {
            ArrayPool<KeyValuePair<string, string>>.Shared.Return(rented, clearArray: true);
        }
    }

    private static void WriteInt(XxHash3 hash, int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        hash.Append(buffer);
    }

    private static void WriteNullableInt(XxHash3 hash, int? value)
    {
        WriteBool(hash, value.HasValue);
        if (value.HasValue)
        {
            WriteInt(hash, value.Value);
        }
    }

    private static void WriteInt64(XxHash3 hash, long value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
        hash.Append(buffer);
    }

    private static void WriteBool(XxHash3 hash, bool value)
    {
        ReadOnlySpan<byte> buffer = [value ? (byte)1 : (byte)0];
        hash.Append(buffer);
    }

    private static void WriteGuid(XxHash3 hash, Guid value)
    {
        Span<byte> buffer = stackalloc byte[16];
        value.TryWriteBytes(buffer);
        hash.Append(buffer);
    }

    private static void WriteNullableGuid(XxHash3 hash, Guid? value)
    {
        WriteBool(hash, value.HasValue);
        if (value.HasValue)
        {
            WriteGuid(hash, value.Value);
        }
    }

    // PostgreSQL timestamptz stores microsecond precision (10 ticks = 1 microsecond)
    private static void WriteDateTimeOffset(XxHash3 hash, DateTimeOffset value)
        => WriteInt64(hash, value.ToUniversalTime().Ticks / 10);

    private static void WriteString(XxHash3 hash, string? value)
    {
        if (value is null)
        {
            WriteInt(hash, -1);
            return;
        }

        var maxByteCount = Encoding.UTF8.GetMaxByteCount(value.Length);
        if (maxByteCount <= 256)
        {
            Span<byte> buffer = stackalloc byte[256];
            var written = Encoding.UTF8.GetBytes(value, buffer);
            WriteInt(hash, written);
            hash.Append(buffer[..written]);
            return;
        }

        var rented = ArrayPool<byte>.Shared.Rent(maxByteCount);
        try
        {
            var written = Encoding.UTF8.GetBytes(value, rented);
            WriteInt(hash, written);
            hash.Append(rented.AsSpan(0, written));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static string FinishHash(XxHash3 hash)
    {
        Span<byte> hashBytes = stackalloc byte[8];
        hash.GetHashAndReset(hashBytes);
        return Convert.ToHexStringLower(hashBytes);
    }
}
