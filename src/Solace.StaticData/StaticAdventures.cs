using System.Collections.Frozen;
using System.Collections.Immutable;
using Solace.Buildplate.Model;

namespace Solace.StaticData;

public sealed class StaticAdventures
{
    private static readonly (string Folder, AdventureRarity Rarity)[] RarityFolders =
    [
        ("common", AdventureRarity.COMMON),
        ("uncommon", AdventureRarity.UNCOMMON),
        ("rare", AdventureRarity.RARE),
        ("epic", AdventureRarity.EPIC),
        ("legendary", AdventureRarity.LEGENDARY),
        ("oobe", AdventureRarity.OOBE),
    ];

    public ImmutableArray<StaticAdventure> Adventures { get; }

    public FrozenDictionary<AdventureRarity, ImmutableArray<StaticAdventure>> ByRarity { get; }

    internal StaticAdventures(string directory)
    {
        try
        {
            var all = ImmutableArray.CreateBuilder<StaticAdventure>();
            var byRarity = new Dictionary<AdventureRarity, ImmutableArray<StaticAdventure>.Builder>();

            foreach (var (folder, rarity) in RarityFolders)
            {
                var folderPath = Path.Combine(directory, folder);
                if (!Directory.Exists(folderPath))
                {
                    continue;
                }

                var list = ImmutableArray.CreateBuilder<StaticAdventure>();
                foreach (var zipPath in Directory.EnumerateFiles(folderPath, "*.zip", SearchOption.TopDirectoryOnly))
                {
                    var buildplate = new StaticBuidplate(zipPath);
                    var metadata = buildplate.ReadMetadata();
                    var effectiveRarity = metadata?.Adventure?.Rarity ?? rarity;

                    var encounterType = metadata?.Adventure?.EncounterType ?? AdventureEncounterType.SHORT_8X8_HOSTILE;
                    var weight = metadata?.Adventure?.Weight is > 0 ? metadata.Adventure.Weight : 10;
                    var blocksPerMeter = metadata?.Adventure?.BlocksPerMeter is > 0 ? metadata.Adventure.BlocksPerMeter : 1;
                    var chestRarity = metadata?.Adventure?.ChestRarity ?? effectiveRarity;
                    var mapIcon = metadata?.Adventure?.MapIcon ?? AdventuresConfig.GetDefaultMapIcon(effectiveRarity);
                    var name = metadata?.Name ?? buildplate.Id.ToString();

                    var adventure = new StaticAdventure(
                        buildplate.Id,
                        zipPath,
                        name,
                        effectiveRarity,
                        encounterType,
                        weight,
                        blocksPerMeter,
                        chestRarity,
                        mapIcon,
                        metadata?.Night ?? false
                    );

                    all.Add(adventure);
                    list.Add(adventure);
                }

                if (list.Count > 0)
                {
                    byRarity[rarity] = list;
                }
            }

            Adventures = all.DrainToImmutable();
            ByRarity = byRarity.ToFrozenDictionary(item => item.Key, item => item.Value.ToImmutable());
        }
        catch (Exception exception)
        {
            throw new StaticDataException(null, exception);
        }
    }

    public sealed record StaticAdventure(
        Guid Id,
        string ZipPath,
        string Name,
        AdventureRarity Rarity,
        AdventureEncounterType EncounterType,
        int Weight,
        int BlocksPerMeter,
        AdventureRarity ChestRarity,
        string MapIcon,
        bool Night
    )
    {
        public Stream OpenRead()
            => File.OpenRead(ZipPath);

        public StaticBuidplate AsStaticBuildplate()
            => new(ZipPath);

        public BuildplateMetadataV2? ReadMetadata()
            => AsStaticBuildplate().ReadMetadata();
    }
}
