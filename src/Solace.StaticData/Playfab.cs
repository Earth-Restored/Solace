using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace Solace.StaticData;

public sealed class Playfab
{
    public readonly Version Version;

    public readonly FrozenDictionary<Guid, Item> Items;

    public readonly ImmutableArray<Tab> StoreTabs;

    public readonly ImmutableArray<string> StoreNotSearchQueryTags;

    internal Playfab(string dir)
    {
        try
        {
            Version = Version.Parse(File.ReadAllText(Path.Combine(dir, "version.txt")));

            var storeTabs = ImmutableArray.CreateBuilder<Tab>(2);
            foreach (var file in Directory.EnumerateFiles(Path.Combine(dir, "store_tabs"))
                .OrderBy(file => int.TryParse(Path.GetFileNameWithoutExtension(file), CultureInfo.InvariantCulture, out var num) ? num : int.MaxValue)
                .ThenBy(file => Path.GetFileName(file), StringComparer.Ordinal))
            {
                if (Path.GetExtension(file) != ".json")
                {
                    continue;
                }

                using (var stream = File.OpenRead(file))
                {
                    var tab = JsonSerializer.Deserialize(stream, AppJsonContext.Default.Tab);

                    Debug.Assert(tab is not null);

                    storeTabs.Add(tab);
                }
            }

            StoreTabs = storeTabs.DrainToImmutable();

            StoreNotSearchQueryTags = [.. File.ReadLines(Path.Combine(dir, "store_not_search_query_tags.txt"))
                .Where(line => !string.IsNullOrWhiteSpace(line) && line.Length > 0)];

            List<Item> items = [];
            foreach (var file in Directory.EnumerateFiles(Path.Combine(dir, "items")))
            {
                if (Path.GetExtension(file) != ".json")
                {
                    continue;
                }

                using (var stream = File.OpenRead(file))
                {
                    var item = JsonSerializer.Deserialize(stream, AppJsonContext.Default.PlayfabItem);

                    Debug.Assert(item is not null);

                    items.Add(item);
                }
            }

            items.Add(new Item(
                true,
                new Item.QueryManifestData(
                    new Version(0, 25, 0),
                    new Version(1, 0, 20),
                    StoreTabs,
                    StoreNotSearchQueryTags
                ),
                "Home L1",
                "Home L1",
                null,
                new(2020, 12, 10, 18, 59, 39, 396, DateTimeKind.Utc),
                new(2021, 1, 4, 19, 42, 53, 773, DateTimeKind.Utc),
                new(2021, 1, 5, 17, 0, 0, DateTimeKind.Utc),
                Guid.Parse("06e44b91-e7f5-46b6-9986-ca755890f3bf"),
                null,
                "B63A0803D3653643",
                "3C0BE9326354CBB7",
                ["mctestdefault"],
                new Dictionary<string, Item.KeywordValues>(StringComparer.Ordinal) { ["en-US"] = new([]), ["NEUTRAL"] = new([]), ["neutral"] = new([]), },
                new Item.QueryManifestContent(
                    Guid.Parse("f3f2b4fc-f144-4357-9e41-198db3a47957"),
                    "/playfab/master_loc_contents.json",
                    new Version(6555, 6555, 6555),
                    new Version(1, 2, 0),
                    [],
                    "resourcebinary"
                ),
                [],
                new Dictionary<string, string>(StringComparer.Ordinal) { ["en-US"] = "Home L1" },
                new Dictionary<string, string>(StringComparer.Ordinal) { ["en-US"] = "Home L1" }
            ));

            Items = items.ToFrozenDictionary(item => item.Id);
        }
        catch (Exception exception)
        {
            throw new StaticDataException(null, exception);
        }
    }

    [JsonConverter(typeof(JsonStringEnumConverter<ContentType>))]
    public enum ContentType
    {
        Durable,
        Collection,
        Bundle,
        Persona,
        Genoa,
        BuildplateOffer,
        RubyOffer,
        InventoryItemOffer,
    }

    public sealed record Item(
        bool Purchasable,
        Item.ItemData Data,
        string Title,
        string Description,
        Guid? ThumbnailImageId,
        DateTime CreationDate,
        DateTime LastModifiedDate,
        DateTime StartDate,
        Guid Id,
        Guid? FriendlyId,
        string SourceEntityId,
        string CreatorEntityId,
        IReadOnlyList<string> Tags,
        IReadOnlyDictionary<string, Item.KeywordValues> Keywords,
        Item.QueryManifestContent? ManifestContent,
        IReadOnlyList<Item.ItemReference> ItemReferences,
        IReadOnlyDictionary<string, string> TitleTranslations,
        IReadOnlyDictionary<string, string> DescriptionTranslations
    )
    {
        public sealed record KeywordValues(
            IReadOnlyList<string> Values
        );

        [JsonConverter(typeof(JsonStringEnumConverter<Rarity>))]
        public enum Rarity
        {
            None,
            Common,
            Uncommon,
            Rare,
            Epic,
            Legendary,
        }

        [JsonConverter(typeof(JsonStringEnumConverter<BuildplateSize>))]
        public enum BuildplateSize
        {
            Small,
            Medium,
            Large,
        }

        public sealed record QueryManifestContent(
            Guid Id,
            string Url,
            Version MaxClientVersion,
            Version MinClientVersion,
            IReadOnlyList<string> Tags,
            string Type
        );

        [JsonPolymorphic(TypeDiscriminatorPropertyName = "Type")]
        [JsonDerivedType(typeof(BuildplateData), "Buildplate")]
        [JsonDerivedType(typeof(InventoryItemData), "InventoryItem")]
        public abstract record ItemData
        {
        }

        public sealed record BuildplateData(
            Guid Id,
            int Cost,
            BuildplateSize Size,
            int UnlockLevel,
            Rarity Rarity,
            Version Version
        ) : ItemData;

        public sealed record InventoryItemData(
            Guid Id,
            int Cost,
            int Amount,
            Rarity Rarity,
            Version Version
        ) : ItemData;

        // does not have type discriminator, so cannot be loaded from items, instead created manually from store tabs
        public sealed record QueryManifestData(
            Version MinClientVersion,
            Version MaxClientVersion,
            IReadOnlyList<Tab> Tabs,
            IReadOnlyList<string> GlobalNotSearchQueryTags
        ) : ItemData;

        public sealed record ItemReference(
            Guid Id,
            int Amount
        );
    }

    public sealed record Tab(
        string TabId,
        string TabTitle,
        string TabIcon,
        IReadOnlyList<Tab.ScreenLayoutQuery> ScreenLayoutQueries
    )
    {
        public sealed record ScreenLayoutQuery(
            ColumnType ColumnType,
            IReadOnlyList<Query> Queries,
            Guid ComponentId
        );

        [JsonConverter(typeof(JsonStringEnumConverter<ColumnType>))]
        public enum ColumnType
        {
            Rectangle,
            Square,
            Grid,
        }

        public sealed record Query(
            IReadOnlyList<string> ProductIds,
            IReadOnlyList<ContentType> QueryContentTypes,
            int TopCount
        );
    }
}
