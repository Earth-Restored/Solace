using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Solace.AuthServer.Features.PlayfabApi;
using Solace.AuthServer.Features.PlayfabApi.Skins;
using Solace.Common.Asp;
using Solace.Common.Asp.Auth;
using Solace.Db.Earth;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    private static readonly SemaphoreSlim SkinProfileCreationLock = new(1, 1);

    private static readonly byte[] TestSkinPngBytes =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x40, 0x00, 0x00, 0x00, 0x40,
        0x08, 0x06, 0x00, 0x00, 0x00, 0xAA, 0x69, 0x71,
        0xDE, 0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E,
        0x44, 0xAE, 0x42, 0x60, 0x82,
    ];

    [Test]
    public async Task Playfab_CustomSkin_NoSkin_ReturnsDefaultPersonaAndEmptyInventory(CancellationToken cancellationToken)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
        var cryptoSecrets = await earthDb.GetOrInitializeSecretsAsync();

        var profile = await CreateSkinTestProfileAsync(earthDb, "noskin", null, false, cancellationToken);

        try
        {
            // 1. GetObjects returns default persona (not custom skin)
            using var objectsReq = CreatePlayfabPost("/20CA2.playfabapi.com/Object/GetObjects", profile.Id, "master_player_account", cryptoSecrets, $$"""
                {
                    "Entity": {
                        "Id": "{{profile.Id}}",
                        "Type": "master_player_account"
                    }
                }
                """);
            using var objectsRes = await _fixture.AuthServerClient.SendAsync(objectsReq, cancellationToken);
            var objectsData = await ValidatePlayfabResponse(objectsRes, cancellationToken);

            var personaUniversalApp = objectsData["Objects"]?["personaProfile"]?["DataObject"]?["personaCollection"]?["universalApp"] as JsonArray;
            await Assert.That(personaUniversalApp).IsNotNull();
            var hasCustomSkin = personaUniversalApp!.Any(item => item?["id"]?.GetValue<string>()?.EndsWith("_custom_skin", StringComparison.Ordinal) == true);
            await Assert.That(hasCustomSkin).IsFalse();

            // 2. GetInventoryItems returns empty inventory and null receipt
            using var invReq = CreatePlayfabPost("/20CA2.playfabapi.com/inventory/GetInventoryItems", profile.Id, "master_player_account", cryptoSecrets, """
                {
                    "ReceiptData": {
                        "DeviceId": "test-device-noskin"
                    }
                }
                """);
            using var invRes = await _fixture.AuthServerClient.SendAsync(invReq, cancellationToken);
            var invData = await ValidatePlayfabResponse(invRes, cancellationToken);

            var items = invData["Items"] as JsonArray;
            await Assert.That(items).IsNotNull();
            await Assert.That(items!.Count).IsEqualTo(0);
            await Assert.That(invData["Receipt"]).IsNull();

            // 3. Unknown skin pack zip returns 404
            using var zipRes = await _fixture.AuthServerClient.GetAsync($"/playfab/skins/{Guid.NewGuid()}.zip", cancellationToken);
            await Assert.That(zipRes.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        }
        finally
        {
            var profileId = profile.Id;
            await earthDb.Profiles.Where(p => p.Id == profileId).ExecuteDeleteAsync(cancellationToken);
        }
    }

    [Test]
    public async Task Playfab_CustomSkin_EndToEnd_PersonaReceiptCatalogAndEncryptedPack(CancellationToken cancellationToken)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
        var cryptoSecrets = await earthDb.GetOrInitializeSecretsAsync();

        var profile = await CreateSkinTestProfileAsync(earthDb, "skin", TestSkinPngBytes, isSkinSlim: true, cancellationToken);

        try
        {
            // 1. Object/GetObjects references custom skin pack
            using var objectsReq = CreatePlayfabPost("/20CA2.playfabapi.com/Object/GetObjects", profile.Id, "master_player_account", cryptoSecrets, $$"""
                {
                    "Entity": {
                        "Id": "{{profile.Id}}",
                        "Type": "master_player_account"
                    }
                }
                """);
            using var objectsRes = await _fixture.AuthServerClient.SendAsync(objectsReq, cancellationToken);
            var objectsData = await ValidatePlayfabResponse(objectsRes, cancellationToken);

            var personaEntry = (objectsData["Objects"]?["personaProfile"]?["DataObject"]?["personaCollection"]?["universalApp"] as JsonArray)?[0] as JsonObject;
            await Assert.That(personaEntry).IsNotNull();
            await Assert.That(personaEntry!["typeId"]?.GetValue<string>()).IsEqualTo("skin");

            var packIdStr = personaEntry["packId"]?.GetValue<string>();
            await Assert.That(packIdStr).IsNotNullOrWhiteSpace();
            var packId = Guid.Parse(packIdStr!);
            await Assert.That(personaEntry["id"]?.GetValue<string>()).IsEqualTo($"{packId}_custom_skin");

            var persona2App = objectsData["Objects"]?["personaProfile2"]?["DataObject"]?["personaCollection"]?["universalApp"] as JsonArray;
            await Assert.That(persona2App).IsNotNull();
            await Assert.That(persona2App![0]?["arm"]?.GetValue<string>()).IsEqualTo("slim");
            await Assert.That(persona2App[0]?["skin"]?.GetValue<bool>()).IsTrue();
            await Assert.That(persona2App[1]?["id"]?.GetValue<string>()).IsEqualTo($"{packId}.custom_skin");

            // 2. Fetch receipt issuer PEM certificate
            using var certRes = await _fixture.AuthServerClient.GetAsync("/20CA2.playfabapi.com/inventory/GetReceiptIssuerCertificateAsPem", cancellationToken);
            var certData = await ValidatePlayfabResponse(certRes, cancellationToken);
            var pemCert = certData["PemCert"]?.GetValue<string>();
            await Assert.That(pemCert).IsNotNullOrWhiteSpace();

            using var cert = X509Certificate2.CreateFromPem(pemCert!);
            using var rsaPublicKey = cert.GetRSAPublicKey();
            await Assert.That(rsaPublicKey).IsNotNull();

            Span<byte> sha1Thumb = stackalloc byte[20];
#pragma warning disable CA5350 // Do Not Use Weak Cryptographic Algorithms - required by x5t SHA-1 thumbprint
            SHA1.HashData(cert.RawData, sha1Thumb);
#pragma warning restore CA5350
            var expectedX5t = Base64UrlEncode(sha1Thumb);

            // 3. GetInventoryItems returns signed RS256 JWT receipt verified by the PEM cert
            using var invReq = CreatePlayfabPost("/20CA2.playfabapi.com/inventory/GetInventoryItems", profile.Id, "master_player_account", cryptoSecrets, """
                {
                    "ReceiptData": {
                        "DeviceId": "test-device-skin"
                    }
                }
                """);
            using var invRes = await _fixture.AuthServerClient.SendAsync(invReq, cancellationToken);
            var invData = await ValidatePlayfabResponse(invRes, cancellationToken);

            var invItems = invData["Items"] as JsonArray;
            await Assert.That(invItems).IsNotNull();
            await Assert.That(invItems!.Count).IsEqualTo(1);
            await Assert.That(invItems[0]?["ItemId"]?.GetValue<string>()).IsEqualTo(packId.ToString());

            var receiptJwt = invData["Receipt"]?.GetValue<string>();
            await Assert.That(receiptJwt).IsNotNullOrWhiteSpace();
            await Assert.That(invItems[0]?["Receipt"]?.GetValue<string>()).IsEqualTo(receiptJwt);

            var jwtParts = receiptJwt!.Split('.');
            await Assert.That(jwtParts.Length).IsEqualTo(3);

            var jwtHeader = JsonNode.Parse(Base64UrlDecode(jwtParts[0])) as JsonObject;
            await Assert.That(jwtHeader?["alg"]?.GetValue<string>()).IsEqualTo("RS256");
            await Assert.That(jwtHeader?["typ"]?.GetValue<string>()).IsEqualTo("JWT");
            await Assert.That(jwtHeader?["x5t"]?.GetValue<string>()).IsEqualTo(expectedX5t);

            var signatureValid = rsaPublicKey!.VerifyData(
                Encoding.ASCII.GetBytes($"{jwtParts[0]}.{jwtParts[1]}"),
                Base64UrlDecode(jwtParts[2]),
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1
            );
            await Assert.That(signatureValid).IsTrue();

            var jwtPayload = JsonNode.Parse(Base64UrlDecode(jwtParts[1])) as JsonObject;
            await Assert.That(jwtPayload?["iss"]?.GetValue<string>()).IsEqualTo("https://playfab.com");
            await Assert.That(jwtPayload?["aud"]?.GetValue<string>()).IsEqualTo("https://playfab.com/B63A0803D3653643/");
            await Assert.That(jwtPayload?["Receipt"]?["EntityId"]?.GetValue<string>()).IsEqualTo($"master_player_account!{profile.Id}");
            var entitlement = (jwtPayload?["Receipt"]?["Entitlements"] as JsonArray)?[0] as JsonObject;
            await Assert.That(entitlement?["FriendlyId"]?.GetValue<string>()).IsEqualTo(packId.ToString());
            await Assert.That(entitlement?["Quantity"]?.GetValue<int>()).IsEqualTo(1);

            // 4. Catalog/Search (both id and packIdentity filters) & Catalog/GetPublishedItem find the custom skin pack
            foreach (var filter in new[]
            {
                $"tags/any(t: t eq '{packId}')",
                $"contentType eq 'MarketplaceDurableCatalog_V1.2' and displayProperties/packIdentity/any(p: p/uuid eq {packId})",
            })
            {
                using var searchReq = CreatePlayfabPost("/20CA2.playfabapi.com/Catalog/Search", profile.Id, "title_player_account", cryptoSecrets, $$"""
                    {
                        "Filter": "{{filter}}",
                        "Count": true
                    }
                    """);
                using var searchRes = await _fixture.AuthServerClient.SendAsync(searchReq, cancellationToken);
                var searchData = await ValidatePlayfabResponse(searchRes, cancellationToken);

                var searchItems = searchData["Items"] as JsonArray;
                await Assert.That(searchItems).IsNotNull();
                await Assert.That(searchItems!.Count).IsEqualTo(1);
                await Assert.That(searchItems[0]?["Id"]?.GetValue<string>()).IsEqualTo(packId.ToString());

                var packIdentity = (searchItems[0]?["DisplayProperties"]?["packIdentity"] as JsonArray)?[0] as JsonObject;
                await Assert.That(packIdentity?["type"]?.GetValue<string>()).IsEqualTo("skin_pack");
                await Assert.That(packIdentity?["uuid"]?.GetValue<string>()).IsEqualTo(packId.ToString());
            }

            using var pubReq = CreatePlayfabPost("/20CA2.playfabapi.com/Catalog/GetPublishedItem", profile.Id, "title_player_account", cryptoSecrets, $$"""
                {
                    "ItemId": "{{packId}}"
                }
                """);
            using var pubRes = await _fixture.AuthServerClient.SendAsync(pubReq, cancellationToken);
            var pubData = await ValidatePlayfabResponse(pubRes, cancellationToken);
            var contentUrl = (pubData["Item"]?["Contents"] as JsonArray)?[0]?["Url"]?.GetValue<string>();
            await Assert.That(contentUrl).IsNotNullOrWhiteSpace();
            await Assert.That(contentUrl!).EndsWith($"/playfab/skins/{packId}.zip", StringComparison.Ordinal);

            // 5. Download skin pack zip and verify AES-256-CFB8 decryption, manifest, skins.json, skin.png, and signatures.json
            using var zipRes = await _fixture.AuthServerClient.GetAsync($"/playfab/skins/{packId}.zip", cancellationToken);
            await Assert.That(zipRes).IsOk();
            await Assert.That(zipRes.Headers.AcceptRanges).Contains("bytes");

            var zipBytes = await zipRes.Content.ReadAsByteArrayAsync(cancellationToken);
            using var zipStream = new MemoryStream(zipBytes);
            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);

            var manifestBytes = ReadZipEntry(archive, "skin_pack/manifest.json");
            var skinsEncrypted = ReadZipEntry(archive, "skin_pack/skins.json");
            var geometryEncrypted = ReadZipEntry(archive, "skin_pack/geometry.json");
            var langBytes = ReadZipEntry(archive, "skin_pack/texts/en_US.lang");
            var skinPngEncrypted = ReadZipEntry(archive, "skin_pack/skin.png");
            var signaturesEncrypted = ReadZipEntry(archive, "skin_pack/signatures.json");
            var contentsBytes = ReadZipEntry(archive, "skin_pack/contents.json");

            // Verify manifest.json
            var manifestJson = JsonNode.Parse(manifestBytes) as JsonObject;
            await Assert.That(manifestJson?["header"]?["uuid"]?.GetValue<string>()).IsEqualTo(packId.ToString());
            await Assert.That((manifestJson?["modules"] as JsonArray)?[0]?["type"]?.GetValue<string>()).IsEqualTo("skin_pack");

            // Verify contents.json 256-byte header & decrypt payload with default encryption key
            await Assert.That(contentsBytes.Length).IsGreaterThan(256);
            await Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(contentsBytes.AsSpan(0, 4))).IsEqualTo(0u);
            await Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(contentsBytes.AsSpan(4, 4))).IsEqualTo(0x9BCFB9FCu);
            var headerUuidLen = contentsBytes[16];
            await Assert.That(Encoding.ASCII.GetString(contentsBytes, 17, headerUuidLen)).IsEqualTo(packId.ToString());

            var contentsPlain = DecryptAes256Cfb8(contentsBytes.AsSpan(256), SkinPackService.DefaultEncryptionKey);
            var contentsJson = JsonNode.Parse(contentsPlain) as JsonObject;
            var contentEntries = (contentsJson?["content"] as JsonArray)!
                .ToDictionary(
                    e => e!["path"]!.GetValue<string>(),
                    e => e!["key"]?.GetValue<string>(),
                    StringComparer.Ordinal
                );

            await Assert.That(contentEntries["manifest.json"]).IsNull();
            await Assert.That(contentEntries["texts/en_US.lang"]).IsNull();
            await Assert.That(contentEntries["skins.json"]).IsNotNull();
            await Assert.That(contentEntries["geometry.json"]).IsNotNull();
            await Assert.That(contentEntries["skin.png"]).IsNotNull();
            await Assert.That(contentEntries["signatures.json"]).IsNotNull();

            // Decrypt and verify skins.json
            var skinsPlain = DecryptAes256Cfb8(skinsEncrypted, contentEntries["skins.json"]!);
            var skinsJson = JsonNode.Parse(skinsPlain) as JsonObject;
            var skinEntry = (skinsJson?["skins"] as JsonArray)?[0] as JsonObject;
            await Assert.That(skinEntry?["localization_name"]?.GetValue<string>()).IsEqualTo("custom_skin");
            await Assert.That(skinEntry?["geometry"]?.GetValue<string>()).IsEqualTo(SkinPackService.CustomSlimGeometryName);
            await Assert.That(skinEntry?["texture"]?.GetValue<string>()).IsEqualTo("skin.png");

            // Decrypt and verify geometry.json has bumped inflate on body overlay bones
            var geometryPlain = DecryptAes256Cfb8(geometryEncrypted, contentEntries["geometry.json"]!);
            var geometryJson = JsonNode.Parse(geometryPlain) as JsonObject;
            var bones = geometryJson?[SkinPackService.CustomSlimGeometryName]?["bones"] as JsonArray;
            await Assert.That(bones).IsNotNull();
            var jacketBone = bones!.First(b => b?["name"]?.GetValue<string>() is "jacket");
            await Assert.That(jacketBone?["cubes"]?[0]?["inflate"]?.GetValue<float>()).IsEqualTo(SkinPackService.BodyOverlayInflate);

            // Decrypt and verify skin.png matches original bytes exactly
            var skinPngPlain = DecryptAes256Cfb8(skinPngEncrypted, contentEntries["skin.png"]!);
            await Assert.That(skinPngPlain.SequenceEqual(TestSkinPngBytes)).IsTrue();

            // Decrypt and verify signatures.json hashes match on-disk zip entry bytes
            var signaturesPlain = DecryptAes256Cfb8(signaturesEncrypted, contentEntries["signatures.json"]!);
            var signaturesArray = JsonNode.Parse(signaturesPlain) as JsonArray;
            await Assert.That(signaturesArray).IsNotNull();
            var expectedDiskFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["manifest.json"] = manifestBytes,
                ["skins.json"] = skinsEncrypted,
                ["geometry.json"] = geometryEncrypted,
                ["skin.png"] = skinPngEncrypted,
                ["texts/en_US.lang"] = langBytes,
            };
            await Assert.That(signaturesArray!.Count).IsEqualTo(expectedDiskFiles.Count);
            foreach (var sigNode in signaturesArray)
            {
                var path = sigNode!["path"]!.GetValue<string>();
                var hash = sigNode["hash"]!.GetValue<string>();
                var expectedHash = Convert.ToBase64String(SHA256.HashData(expectedDiskFiles[path]));
                await Assert.That(hash).IsEqualTo(expectedHash);
            }
        }
        finally
        {
            var profileId = profile.Id;
            await earthDb.Profiles.Where(p => p.Id == profileId).ExecuteDeleteAsync(cancellationToken);
        }
    }

    [Test]
    public async Task Playfab_CustomSkin_WideGeometry_UsesCustomGeometry(CancellationToken cancellationToken)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
        var cryptoSecrets = await earthDb.GetOrInitializeSecretsAsync();

        var profile = await CreateSkinTestProfileAsync(earthDb, "wide", TestSkinPngBytes, isSkinSlim: false, cancellationToken);

        try
        {
            using var objectsReq = CreatePlayfabPost("/20CA2.playfabapi.com/Object/GetObjects", profile.Id, "master_player_account", cryptoSecrets, $$"""
                {
                    "Entity": {
                        "Id": "{{profile.Id}}",
                        "Type": "master_player_account"
                    }
                }
                """);
            using var objectsRes = await _fixture.AuthServerClient.SendAsync(objectsReq, cancellationToken);
            var objectsData = await ValidatePlayfabResponse(objectsRes, cancellationToken);

            var packId = Guid.Parse(objectsData["Objects"]!["personaProfile"]!["DataObject"]!["personaCollection"]!["universalApp"]![0]!["packId"]!.GetValue<string>());
            await Assert.That(objectsData["Objects"]!["personaProfile2"]!["DataObject"]!["personaCollection"]!["universalApp"]![0]!["arm"]!.GetValue<string>()).IsEqualTo("wide");

            using var zipRes = await _fixture.AuthServerClient.GetAsync($"/playfab/skins/{packId}.zip", cancellationToken);
            await Assert.That(zipRes).IsOk();
            using var zipStream = new MemoryStream(await zipRes.Content.ReadAsByteArrayAsync(cancellationToken));
            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);

            var contentsBytes = ReadZipEntry(archive, "skin_pack/contents.json");
            var contentsPlain = DecryptAes256Cfb8(contentsBytes.AsSpan(256), SkinPackService.DefaultEncryptionKey);
            var skinsKey = (JsonNode.Parse(contentsPlain)!["content"] as JsonArray)!
                .First(e => e!["path"]!.GetValue<string>() is "skins.json")!["key"]!.GetValue<string>();

            var skinsPlain = DecryptAes256Cfb8(ReadZipEntry(archive, "skin_pack/skins.json"), skinsKey);
            var geometry = JsonNode.Parse(skinsPlain)!["skins"]![0]!["geometry"]!.GetValue<string>();
            await Assert.That(geometry).IsEqualTo(SkinPackService.CustomWideGeometryName);
        }
        finally
        {
            var profileId = profile.Id;
            await earthDb.Profiles.Where(p => p.Id == profileId).ExecuteDeleteAsync(cancellationToken);
        }
    }

    private static async Task<Db.Earth.Models.ProfileEF> CreateSkinTestProfileAsync(EarthDbContext earthDb, string prefix, byte[]? skinImageData, bool isSkinSlim, CancellationToken cancellationToken)
    {
        await SkinProfileCreationLock.WaitAsync(cancellationToken);
        try
        {
            var profile = await earthDb.GetOrCreateAccount(Guid.CreateVersion7(), null);
            profile.Username = $"{prefix}_{Guid.NewGuid():N}"[..20];
            profile.SkinImageData = skinImageData;
            profile.IsSkinSlim = isSkinSlim;
            await earthDb.SaveChangesAsync(cancellationToken);
            return profile;
        }
        finally
        {
            SkinProfileCreationLock.Release();
        }
    }

    private static HttpRequestMessage CreatePlayfabPost(string url, Guid entityId, string entityType, CryptoSecrets cryptoSecrets, string jsonBody)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url);
        var jwt = JwtUtils.Sign(new EntityToken(entityId, entityType), cryptoSecrets.PlayfabEntityTokenSecret, ValidityDatePair.Create(5, TimeProvider.System));
        request.Headers.Add("X-EntityToken", jwt);
        request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        return request;
    }

    private static byte[] ReadZipEntry(ZipArchive archive, string entryName)
    {
        var entry = archive.GetEntry(entryName)
            ?? throw new InvalidOperationException($"Missing zip entry '{entryName}'.");
        using var stream = entry.Open();
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static byte[] DecryptAes256Cfb8(ReadOnlySpan<byte> ciphertext, string asciiKey32)
    {
        var keyBytes = Encoding.ASCII.GetBytes(asciiKey32);
        using var aes = Aes.Create();
        aes.Key = keyBytes;

        var output = new byte[ciphertext.Length];
        Span<byte> shiftRegister = stackalloc byte[16];
        Span<byte> encryptedBlock = stackalloc byte[16];
        keyBytes.AsSpan(0, 16).CopyTo(shiftRegister);

        for (var i = 0; i < ciphertext.Length; i++)
        {
            aes.EncryptEcb(shiftRegister, encryptedBlock, PaddingMode.None);
            var cipherByte = ciphertext[i];
            output[i] = (byte)(cipherByte ^ encryptedBlock[0]);

            shiftRegister[1..].CopyTo(shiftRegister);
            shiftRegister[15] = cipherByte;
        }

        return output;
    }

    private static string Base64UrlEncode(ReadOnlySpan<byte> data)
        => Convert.ToBase64String(data)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static byte[] Base64UrlDecode(string base64Url)
    {
        var padded = base64Url.Replace('-', '+').Replace('_', '/');
        padded = (padded.Length % 4) switch
        {
            2 => padded + "==",
            3 => padded + "=",
            _ => padded,
        };

        return Convert.FromBase64String(padded);
    }
}
