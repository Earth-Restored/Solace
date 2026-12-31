using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Solace.AuthServer.Features.PlayfabApi.Catalog;
using Solace.Db.Earth;

namespace Solace.AuthServer.Features.PlayfabApi.Skins;

public sealed partial class SkinPackService
{
    public const string DefaultEncryptionKey = "EarthRestoredCustomSkinPackKey01";

    private const uint ContentsJsonMagic = 0x9BCFB9FCu;
    private const int ContentsJsonHeaderSize = 256;

    private readonly string _encryptionKey;
    private readonly TimeProvider _timeProvider;

    public SkinPackService(IConfiguration configuration, TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        var configuredKey = configuration["SkinPackEncryptionKey"];
        _encryptionKey = string.IsNullOrEmpty(configuredKey) ? DefaultEncryptionKey : configuredKey;

        if (_encryptionKey.Length != 32 || !Ascii.IsValid(_encryptionKey) || _encryptionKey.Contains('\0', StringComparison.Ordinal))
        {
            throw new InvalidOperationException("SkinPackEncryptionKey must be exactly 32 non-null ASCII characters.");
        }
    }

    private static readonly Guid SkinNamespace = Guid.Parse("e8b5d38b-6f77-4b71-9cb6-a67b41b9d401");
    private static readonly Guid ModuleNamespace = Guid.Parse("f9c6e49c-7a88-4c82-adbf-b78c52cae502");
    private static readonly Guid InstanceNamespace = Guid.Parse("a1d7f5ad-8b99-4d93-bec0-c89d63dbf603");

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex GuidRegex();

    private readonly ConcurrentDictionary<Guid, Guid> _packIdToProfileId = [];

    public const string CustomWideGeometryName = "geometry.humanoid.custom.solace";
    public const string CustomSlimGeometryName = "geometry.humanoid.customSlim.solace";
    public const float BodyOverlayInflate = 0.25f;

    public Guid ComputePackId(Guid playerId, ReadOnlySpan<byte> skinBytes)
    {
        var skinHash = SHA256.HashData(skinBytes);
        var keyHash = SHA256.HashData(Encoding.ASCII.GetBytes(_encryptionKey));
        var input = $"v4:{playerId:N}:{Convert.ToHexString(skinHash)}:{Convert.ToHexString(keyHash)}";

        return CreateDeterministicGuid(SkinNamespace, Encoding.UTF8.GetBytes(input));
    }

    public Guid ComputeModuleId(Guid playerId, ReadOnlySpan<byte> skinBytes)
    {
        var skinHash = SHA256.HashData(skinBytes);
        var keyHash = SHA256.HashData(Encoding.ASCII.GetBytes(_encryptionKey));
        var input = $"v4:{playerId:N}:module:{Convert.ToHexString(skinHash)}:{Convert.ToHexString(keyHash)}";

        return CreateDeterministicGuid(ModuleNamespace, Encoding.UTF8.GetBytes(input));
    }

    public Guid ComputeInstanceId(Guid packId)
        => CreateDeterministicGuid(InstanceNamespace, Encoding.UTF8.GetBytes(packId.ToString()));

    public void RegisterPack(Guid packId, Guid profileId)
        => _packIdToProfileId[packId] = profileId;

    public async Task<Guid?> ResolveProfileIdAsync(Guid packId, IDbContextFactory<EarthDbContext> earthDbFactory, CancellationToken cancellationToken = default)
    {
        if (_packIdToProfileId.TryGetValue(packId, out var cachedProfileId))
        {
            return cachedProfileId;
        }

        await using var earthDb = await earthDbFactory.CreateDbContextAsync(cancellationToken);
        var profilesWithSkins = earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.SkinImageData != null)
            .Select(profile => new { profile.Id, profile.SkinImageData, });

        await foreach (var profile in profilesWithSkins
            .AsAsyncEnumerable()
            .WithCancellation(cancellationToken))
        {
            if (profile.SkinImageData is null)
            {
                continue;
            }

            var computedPackId = ComputePackId(profile.Id, profile.SkinImageData);
            _packIdToProfileId[computedPackId] = profile.Id;

            if (computedPackId == packId)
            {
                return profile.Id;
            }
        }

        return null;
    }

    public async Task<CatalogItem?> TryGetCatalogItemAsync(Guid packId, IDbContextFactory<EarthDbContext> earthDbFactory, CancellationToken cancellationToken = default)
    {
        var profileId = await ResolveProfileIdAsync(packId, earthDbFactory, cancellationToken);
        if (profileId is null)
        {
            return null;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var displayProperties = CatalogItem.DisplayPropertiesR.CreatePersona(
            creatorName: "Minecraft",
            price: 0,
            purchasable: true,
            rarity: "common",
            packIdentity: [
                new CatalogItem.PackIdentity("skin_pack", packId, new Version(1, 0, 0))
            ],
            offerId: packId,
            pieceType: null
        );

        return new CatalogItem(
            new CatalogItem.Entity("B63A0803D3653643", "namespace", "namespace"),
            new CatalogItem.Entity("B63A0803D3653643", "namespace", "namespace"),
            packId,
            "bundle",
            [],
            null,
            new(StringComparer.Ordinal) { ["en-US"] = "Custom Skin", ["neutral"] = "Custom Skin", ["NEUTRAL"] = "Custom Skin" },
            new(StringComparer.Ordinal) { ["en-US"] = "Custom Skin", ["neutral"] = "Custom Skin", ["NEUTRAL"] = "Custom Skin" },
            new(StringComparer.Ordinal) { ["en-US"] = new([]), ["neutral"] = new([]), ["NEUTRAL"] = new([]) },
            "MarketplaceDurableCatalog_V1.2",
            new CatalogItem.Entity("301F442C3B63DC20", "title_player_account", "title_player_account"),
            new CatalogItem.Entity("301F442C3B63DC20", "title_player_account", "title_player_account"),
            false,
            ["android.googleplay", "ios.store", "title.earth"],
            [packId.ToString()],
            now,
            now,
            null,
            [
                new CatalogItem.QueryManifestContent(
                    Guid.CreateVersion7(),
                    $"/playfab/skins/{packId}.zip",
                    "65535.65535.65535",
                    "0.0.0",
                    [],
                    "skinbinary"
                )
            ],
            [],
            [],
            null,
            null,
            [],
            displayProperties
        );
    }

    public async Task<IReadOnlyList<CatalogItem>> GetMatchingCatalogItemsAsync(
        string filter,
        IDbContextFactory<EarthDbContext> earthDbFactory,
        CancellationToken cancellationToken = default
    )
    {
        var matches = GuidRegex().Matches(filter);
        if (matches.Count is 0)
        {
            return [];
        }

        HashSet<Guid> candidateIds = [];
        foreach (Match match in matches)
        {
            if (Guid.TryParse(match.ValueSpan, out var guid))
            {
                candidateIds.Add(guid);
            }
        }

        if (candidateIds.Count is 0)
        {
            return [];
        }

        List<CatalogItem> items = [];
        var dbRefreshed = false;

        foreach (var candidateId in candidateIds)
        {
            if (!_packIdToProfileId.ContainsKey(candidateId) && !dbRefreshed)
            {
                dbRefreshed = true;
                await ResolveProfileIdAsync(candidateId, earthDbFactory, cancellationToken);
            }

            if (_packIdToProfileId.ContainsKey(candidateId))
            {
                var item = await TryGetCatalogItemAsync(candidateId, earthDbFactory, cancellationToken);
                if (item is not null)
                {
                    items.Add(item);
                }
            }
        }

        return items;
    }

    public async Task<byte[]?> TryGetSkinPackZipAsync(Guid packId, IDbContextFactory<EarthDbContext> earthDbFactory, CancellationToken cancellationToken = default)
    {
        var profileId = await ResolveProfileIdAsync(packId, earthDbFactory, cancellationToken);
        if (profileId is null)
        {
            return null;
        }

        await using var earthDb = await earthDbFactory.CreateDbContextAsync(cancellationToken);
        var profile = await earthDb.Profiles
            .AsNoTracking()
            .Select(profile => new { profile.Id, profile.SkinImageData, profile.IsSkinSlim, })
            .FirstOrDefaultAsync(profile => profile.Id == profileId.Value, cancellationToken);

        if (profile?.SkinImageData is null)
        {
            return null;
        }

        var moduleId = ComputeModuleId(profile.Id, profile.SkinImageData);
        return GenerateSkinPackZip(profile.SkinImageData, profile.IsSkinSlim, packId, moduleId, _encryptionKey);
    }

    public static byte[] GenerateSkinPackZip(ReadOnlySpan<byte> skinBytes, bool isSkinSlim, Guid packId, Guid moduleId, string contentKey)
    {
        var manifestBytes = BuildManifestJson(packId, moduleId);
        var skinsPlainBytes = BuildSkinsJson(isSkinSlim);
        var geometryPlainBytes = BuildGeometryJson(isSkinSlim);
        var langPlainBytes = Encoding.UTF8.GetBytes(
            "skinpack.CustomSkinPack=Custom Skin Pack\n" +
            "skin.CustomSkinPack.custom_skin=Custom Skin\n"
        );

        var skinsKey = ComputeFileKey(contentKey, "skins.json");
        var geometryKey = ComputeFileKey(contentKey, "geometry.json");
        var skinPngKey = ComputeFileKey(contentKey, "skin.png");
        var signaturesKey = ComputeFileKey(contentKey, "signatures.json");

        var skinsEncrypted = EncryptAes256Cfb8(skinsPlainBytes, skinsKey);
        var geometryEncrypted = EncryptAes256Cfb8(geometryPlainBytes, geometryKey);
        var skinPngEncrypted = EncryptAes256Cfb8(skinBytes, skinPngKey);

        var signaturesPlainBytes = BuildSignaturesJson(
        [
            ("manifest.json", manifestBytes),
            ("skins.json", skinsEncrypted),
            ("geometry.json", geometryEncrypted),
            ("skin.png", skinPngEncrypted),
            ("texts/en_US.lang", langPlainBytes),
        ]);
        var signaturesEncrypted = EncryptAes256Cfb8(signaturesPlainBytes, signaturesKey);

        var contentsBytes = BuildContentsJson(
            packId,
            contentKey,
            [
                ("manifest.json", null),
                ("skins.json", skinsKey),
                ("geometry.json", geometryKey),
                ("skin.png", skinPngKey),
                ("texts/en_US.lang", null),
                ("signatures.json", signaturesKey),
            ]
        );

        using var memoryStream = new MemoryStream();
        using (var archive = new ZipArchive(memoryStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteZipEntry(archive, "skin_pack/manifest.json", manifestBytes, CompressionLevel.Fastest);
            WriteZipEntry(archive, "skin_pack/skins.json", skinsEncrypted, CompressionLevel.Fastest);
            WriteZipEntry(archive, "skin_pack/geometry.json", geometryEncrypted, CompressionLevel.Fastest);
            WriteZipEntry(archive, "skin_pack/texts/en_US.lang", langPlainBytes, CompressionLevel.Fastest);
            WriteZipEntry(archive, "skin_pack/skin.png", skinPngEncrypted, CompressionLevel.NoCompression);
            WriteZipEntry(archive, "skin_pack/signatures.json", signaturesEncrypted, CompressionLevel.Fastest);
            WriteZipEntry(archive, "skin_pack/contents.json", contentsBytes, CompressionLevel.Fastest);
        }

        return memoryStream.ToArray();
    }

    private static void WriteZipEntry(ZipArchive archive, string entryName, ReadOnlySpan<byte> data, CompressionLevel compressionLevel)
    {
        var entry = archive.CreateEntry(entryName, compressionLevel);
        using var stream = entry.Open();
        stream.Write(data);
    }

    private static byte[] BuildManifestJson(Guid packId, Guid moduleId)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("format_version", 1);

            writer.WriteStartObject("header");
            writer.WriteString("name", "CustomSkinPack");
            writer.WriteString("uuid", packId.ToString());
            writer.WriteStartArray("version");
            writer.WriteNumberValue(1);
            writer.WriteNumberValue(0);
            writer.WriteNumberValue(0);
            writer.WriteEndArray();
            writer.WriteEndObject();

            writer.WriteStartArray("modules");
            writer.WriteStartObject();
            writer.WriteString("type", "skin_pack");
            writer.WriteString("uuid", moduleId.ToString());
            writer.WriteStartArray("version");
            writer.WriteNumberValue(1);
            writer.WriteNumberValue(0);
            writer.WriteNumberValue(0);
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndArray();

            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static byte[] BuildSkinsJson(bool isSkinSlim)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("skins");
            writer.WriteStartObject();
            writer.WriteString("localization_name", "custom_skin");
            writer.WriteString("geometry", isSkinSlim ? CustomSlimGeometryName : CustomWideGeometryName);
            writer.WriteString("texture", "skin.png");
            writer.WriteString("type", "free");
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteString("serialize_name", "CustomSkinPack");
            writer.WriteString("localization_name", "CustomSkinPack");
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static byte[] BuildGeometryJson(bool isSkinSlim)
    {
        var geometryName = isSkinSlim ? CustomSlimGeometryName : CustomWideGeometryName;
        var armPivotY = isSkinSlim ? 21.5f : 22.0f;
        var armWidth = isSkinSlim ? 3.0f : 4.0f;
        var rightArmOriginX = isSkinSlim ? -7.0f : -8.0f;

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("format_version", "1.8.0");
            writer.WriteStartObject(geometryName);
            writer.WriteNumber("texturewidth", 64);
            writer.WriteNumber("textureheight", 64);
            writer.WriteStartArray("bones");

            WriteEmptyBone(writer, "waist", parent: null, pivotX: 0f, pivotY: 12f, pivotZ: 0f);
            WriteCubeBone(writer, "body", "waist", 0f, 24f, 0f, -4f, 12f, -2f, 8f, 12f, 4f, 16, 16, inflate: null);
            WriteCubeBone(writer, "head", "body", 0f, 24f, 0f, -4f, 24f, -4f, 8f, 8f, 8f, 0, 0, inflate: null);
            WriteCubeBone(writer, "hat", "head", 0f, 24f, 0f, -4f, 24f, -4f, 8f, 8f, 8f, 32, 0, inflate: 0.5f);
            WriteCubeBone(writer, "rightArm", "body", -5f, armPivotY, 0f, rightArmOriginX, 12f, -2f, armWidth, 12f, 4f, 40, 16, inflate: null);
            WriteCubeBone(writer, "rightSleeve", "rightArm", -5f, armPivotY, 0f, rightArmOriginX, 12f, -2f, armWidth, 12f, 4f, 40, 32, inflate: BodyOverlayInflate);
            WriteEmptyBone(writer, "rightItem", "rightArm", -6f, 15f, 1f);
            WriteCubeBone(writer, "leftArm", "body", 5f, armPivotY, 0f, 4f, 12f, -2f, armWidth, 12f, 4f, 32, 48, inflate: null);
            WriteCubeBone(writer, "leftSleeve", "leftArm", 5f, armPivotY, 0f, 4f, 12f, -2f, armWidth, 12f, 4f, 48, 48, inflate: BodyOverlayInflate);
            WriteEmptyBone(writer, "leftItem", "leftArm", 6f, 15f, 1f);
            WriteCubeBone(writer, "jacket", "body", 0f, 24f, 0f, -4f, 12f, -2f, 8f, 12f, 4f, 16, 32, inflate: BodyOverlayInflate);
            WriteCubeBone(writer, "rightLeg", parent: null, -1.9f, 12f, 0f, -3.9f, 0f, -2f, 4f, 12f, 4f, 0, 16, inflate: null);
            WriteCubeBone(writer, "rightPants", "rightLeg", -1.9f, 12f, 0f, -3.9f, 0f, -2f, 4f, 12f, 4f, 0, 32, inflate: BodyOverlayInflate);
            WriteCubeBone(writer, "leftLeg", parent: null, 1.9f, 12f, 0f, -0.1f, 0f, -2f, 4f, 12f, 4f, 16, 48, inflate: null);
            WriteCubeBone(writer, "leftPants", "leftLeg", 1.9f, 12f, 0f, -0.1f, 0f, -2f, 4f, 12f, 4f, 0, 48, inflate: BodyOverlayInflate);

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static void WriteEmptyBone(Utf8JsonWriter writer, string name, string? parent, float pivotX, float pivotY, float pivotZ)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        if (parent is not null)
        {
            writer.WriteString("parent", parent);
        }

        WriteVec3(writer, "pivot", pivotX, pivotY, pivotZ);
        writer.WriteEndObject();
    }

    private static void WriteCubeBone(
        Utf8JsonWriter writer,
        string name,
        string? parent,
        float pivotX,
        float pivotY,
        float pivotZ,
        float originX,
        float originY,
        float originZ,
        float sizeX,
        float sizeY,
        float sizeZ,
        int uvX,
        int uvY,
        float? inflate
    )
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        if (parent is not null)
        {
            writer.WriteString("parent", parent);
        }

        WriteVec3(writer, "pivot", pivotX, pivotY, pivotZ);
        writer.WriteStartArray("cubes");
        writer.WriteStartObject();
        WriteVec3(writer, "origin", originX, originY, originZ);
        WriteVec3(writer, "size", sizeX, sizeY, sizeZ);
        writer.WriteStartArray("uv");
        writer.WriteNumberValue(uvX);
        writer.WriteNumberValue(uvY);
        writer.WriteEndArray();
        if (inflate.HasValue)
        {
            writer.WriteNumber("inflate", inflate.Value);
        }

        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteVec3(Utf8JsonWriter writer, string propertyName, float x, float y, float z)
    {
        writer.WriteStartArray(propertyName);
        writer.WriteNumberValue(x);
        writer.WriteNumberValue(y);
        writer.WriteNumberValue(z);
        writer.WriteEndArray();
    }

    private static byte[] BuildSignaturesJson(ReadOnlySpan<(string Path, byte[] OnDiskBytes)> files)
    {
        Span<byte> sha256 = stackalloc byte[32];

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();

            foreach (var (path, onDiskBytes) in files)
            {
                SHA256.HashData(onDiskBytes, sha256);

                writer.WriteStartObject();
                writer.WriteString("path", path);
                writer.WriteString("hash", Convert.ToBase64String(sha256));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return stream.ToArray();
    }

    private static byte[] BuildContentsJson(Guid packId, string contentKey, ReadOnlySpan<(string Path, string? Key)> entries)
    {
        byte[] payloadPlain;

        using (var stream = new MemoryStream())
        {
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteNumber("version", 1);
                writer.WriteStartArray("content");

                foreach (var (path, key) in entries)
                {
                    writer.WriteStartObject();
                    writer.WriteString("path", path);
                    if (key is not null)
                    {
                        writer.WriteString("key", key);
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            payloadPlain = stream.ToArray();
        }

        var encryptedPayload = EncryptAes256Cfb8(payloadPlain, contentKey);

        var result = new byte[ContentsJsonHeaderSize + encryptedPayload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(0, 4), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), ContentsJsonMagic);

        var packIdAscii = Encoding.ASCII.GetBytes(packId.ToString());
        result[16] = (byte)packIdAscii.Length;
        packIdAscii.CopyTo(result.AsSpan(17));

        encryptedPayload.CopyTo(result.AsSpan(ContentsJsonHeaderSize));
        return result;
    }

    private static string ComputeFileKey(string contentKey, string relativePath)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes($"{contentKey}:{relativePath}"), hash);
        return Convert.ToHexStringLower(hash[..16]);
    }

    private static byte[] EncryptAes256Cfb8(ReadOnlySpan<byte> plaintext, string asciiKey32)
    {
        var keyBytes = Encoding.ASCII.GetBytes(asciiKey32);

        using var aes = Aes.Create();
        aes.Key = keyBytes;

        var output = new byte[plaintext.Length];
        Span<byte> shiftRegister = stackalloc byte[16];
        Span<byte> encryptedBlock = stackalloc byte[16];
        keyBytes.AsSpan(0, 16).CopyTo(shiftRegister);

        for (var i = 0; i < plaintext.Length; i++)
        {
            aes.EncryptEcb(shiftRegister, encryptedBlock, PaddingMode.None);
            var cipherByte = (byte)(plaintext[i] ^ encryptedBlock[0]);
            output[i] = cipherByte;

            shiftRegister[1..].CopyTo(shiftRegister);
            shiftRegister[15] = cipherByte;
        }

        return output;
    }

    private static Guid CreateDeterministicGuid(Guid namespaceId, ReadOnlySpan<byte> nameBytes)
    {
        Span<byte> namespaceBytes = stackalloc byte[16];
        namespaceId.TryWriteBytes(namespaceBytes, bigEndian: true, out _);

        Span<byte> dataToHash = new byte[16 + nameBytes.Length];
        namespaceBytes.CopyTo(dataToHash);
        nameBytes.CopyTo(dataToHash[16..]);

        Span<byte> hash = stackalloc byte[20];
#pragma warning disable CA5350 // Do Not Use Weak Cryptographic Algorithms - required for v5
        SHA1.HashData(dataToHash, hash);
#pragma warning restore CA5350 // Do Not Use Weak Cryptographic Algorithms

        // uuid v5
        hash[6] = (byte)((hash[6] & 0x0F) | (5 << 4));
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);

        return new Guid(hash[..16], bigEndian: true);
    }
}
