using System.Buffers.Binary;
using System.IO.Compression;
using Cyotek.Data.Nbt;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;

namespace Solace.ApiServer.Utils;

internal static class PersonaMobSkinSnapshotter
{
    private const int HeaderLength = 0x2000;
    private const int SectorSize = 0x1000;
    private const int ChunkCount = 1024;
    private const int MaxRegionEntryBytes = 16 * 1024 * 1024;
    private const long MaxTotalRegionBytes = 32L * 1024 * 1024;
    private const byte CompressionGzip = 1;
    private const byte CompressionZlib = 2;
    private const byte CompressionNone = 3;

    public static async Task<byte[]> SnapshotMissingSkinsAsync(byte[] serverDataZipBytes, Guid fallbackAccountId, EarthDbContext earthDb, CancellationToken cancellationToken = default)
    {
        using var inputStream = new MemoryStream(serverDataZipBytes, writable: false);
        using var inputZip = new ZipArchive(inputStream, ZipArchiveMode.Read);

        var entityEntries = inputZip.Entries
            .Where(entry => entry.FullName.StartsWith("entities/", StringComparison.OrdinalIgnoreCase)
                && entry.FullName.EndsWith(".mca", StringComparison.OrdinalIgnoreCase)
                && entry.Length is >= HeaderLength and <= MaxRegionEntryBytes)
            .ToList();

        if (entityEntries.Count is 0)
        {
            return serverDataZipBytes;
        }

        var skinCache = new Dictionary<Guid, (byte[]? SkinPng, bool IsSlim)>();
        var updatedRegions = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long totalRegionBytes = 0;

        foreach (var entry in entityEntries)
        {
            if (totalRegionBytes + entry.Length > MaxTotalRegionBytes)
            {
                return serverDataZipBytes;
            }

            byte[] regionBytes;
            using (var entryStream = entry.Open())
            {
                regionBytes = new byte[entry.Length];
                await entryStream.ReadExactlyAsync(regionBytes, cancellationToken);
            }

            totalRegionBytes += regionBytes.Length;

            var updated = await ProcessRegionAsync(regionBytes, fallbackAccountId, earthDb, skinCache, cancellationToken);
            if (updated is not null)
            {
                updatedRegions[entry.FullName] = updated;
            }
        }

        if (updatedRegions.Count is 0)
        {
            return serverDataZipBytes;
        }

        using var outputStream = new MemoryStream();
        using (var outputZip = new ZipArchive(outputStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in inputZip.Entries)
            {
                var outEntry = outputZip.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                using var outEntryStream = outEntry.Open();
                if (updatedRegions.TryGetValue(entry.FullName, out var replaced))
                {
                    await outEntryStream.WriteAsync(replaced, cancellationToken);
                }
                else
                {
                    using var inEntryStream = entry.Open();
                    await inEntryStream.CopyToAsync(outEntryStream, cancellationToken);
                }
            }
        }

        return outputStream.ToArray();
    }

    private static async Task<byte[]?> ProcessRegionAsync(byte[] regionBytes, Guid fallbackAccountId, EarthDbContext earthDb, Dictionary<Guid, (byte[]? SkinPng, bool IsSlim)> skinCache, CancellationToken cancellationToken)
    {
        var chunkBlobs = new byte[]?[ChunkCount];
        var timestamps = new byte[SectorSize];
        Buffer.BlockCopy(regionBytes, SectorSize, timestamps, 0, SectorSize);

        var anyModified = false;

        for (var i = 0; i < ChunkCount; i++)
        {
            var entryValue = BinaryPrimitives.ReadUInt32BigEndian(regionBytes.AsSpan(i * 4));
            var sectorOffset = (int)(entryValue >> 8);
            var sectorCount = (int)(entryValue & 0xFF);

            if (sectorOffset < 2 || sectorCount == 0)
            {
                continue;
            }

            var byteOffset = sectorOffset * SectorSize;
            if (byteOffset + 5 > regionBytes.Length)
            {
                continue;
            }

            var length = BinaryPrimitives.ReadInt32BigEndian(regionBytes.AsSpan(byteOffset));
            if (length <= 1 || byteOffset + 4 + length > regionBytes.Length)
            {
                continue;
            }

            var compressionType = regionBytes[byteOffset + 4];
            var rawChunk = regionBytes.AsSpan(byteOffset + 4, length).ToArray();

            var nbtDoc = ReadChunkNbt(regionBytes.AsSpan(byteOffset + 5, length - 1), compressionType);
            if (nbtDoc is null)
            {
                chunkBlobs[i] = rawChunk;
                continue;
            }

            var chunkModified = false;
            if (nbtDoc.DocumentRoot.Value.TryGetValue("Entities", out var entitiesTag) && entitiesTag is TagList entitiesList)
            {
                foreach (var item in entitiesList.Value)
                {
                    if (item is not TagCompound entityTag)
                    {
                        continue;
                    }

                    if (!entityTag.Value.TryGetValue("id", out var idTag) || idTag is not TagString idStr || idStr.Value != "fountain:persona_mob")
                    {
                        continue;
                    }

                    // already snapshotted - never overwrite so changing skin in webportal won't alter existing buildplates
                    if (entityTag.Value.TryGetValue("PersonaSkinPng", out var existingPng) && existingPng is TagByteArray { Value.Length: > 0 })
                    {
                        continue;
                    }

                    var ownerId = fallbackAccountId;
                    if (entityTag.Value.TryGetValue("OwnerPlayfabId", out var ownerTag)
                        && ownerTag is TagString ownerStr
                        && Guid.TryParse(ownerStr.Value, out var parsedOwner))
                    {
                        ownerId = parsedOwner;
                    }

                    if (!skinCache.TryGetValue(ownerId, out var skinInfo))
                    {
                        var profile = await earthDb.Profiles
                            .AsNoTracking()
                            .Where(profile => profile.Id == ownerId)
                            .Select(profile => new { profile.SkinImageData, profile.IsSkinSlim })
                            .FirstOrDefaultAsync(cancellationToken);

                        skinInfo = (profile?.SkinImageData, profile?.IsSkinSlim ?? false);
                        skinCache[ownerId] = skinInfo;
                    }

                    if (skinInfo.SkinPng is { Length: > 0 })
                    {
                        entityTag.Value.Remove("PersonaSkinPng");
                        entityTag.Value.Add(new TagByteArray("PersonaSkinPng", skinInfo.SkinPng));
                        entityTag.Value.Remove("PersonaSkinIsSlim");
                        entityTag.Value.Add(new TagByte("PersonaSkinIsSlim", skinInfo.IsSlim ? (byte)1 : (byte)0));
                        chunkModified = true;
                    }
                }
            }

            if (chunkModified)
            {
                chunkBlobs[i] = WriteChunkZlib(nbtDoc);
                anyModified = true;
            }
            else
            {
                chunkBlobs[i] = rawChunk;
            }
        }

        if (!anyModified)
        {
            return null;
        }

        using var outStream = new MemoryStream();
        var locations = new byte[SectorSize];
        outStream.Write(locations);
        outStream.Write(timestamps);

        var currentSector = 2;
        Span<byte> lengthPrefix = stackalloc byte[4];
        for (var i = 0; i < ChunkCount; i++)
        {
            var blob = chunkBlobs[i];
            if (blob is null)
            {
                continue;
            }

            var totalBytes = 4 + blob.Length;
            var sectors = (totalBytes + SectorSize - 1) / SectorSize;
            var paddedBytes = sectors * SectorSize;

            BinaryPrimitives.WriteInt32BigEndian(lengthPrefix, blob.Length);
            outStream.Write(lengthPrefix);
            outStream.Write(blob);

            var padding = paddedBytes - totalBytes;
            if (padding > 0)
            {
                outStream.Write(new byte[padding]);
            }

            var locValue = (uint)((currentSector << 8) | (sectors & 0xFF));
            BinaryPrimitives.WriteUInt32BigEndian(locations.AsSpan(i * 4), locValue);
            currentSector += sectors;
        }

        outStream.Position = 0;
        outStream.Write(locations);
        return outStream.ToArray();
    }

    private static NbtDocument? ReadChunkNbt(ReadOnlySpan<byte> compressedData, byte compressionType)
    {
        try
        {
            using var rawStream = new MemoryStream(compressedData.ToArray(), writable: false);
            using Stream decompressed = compressionType switch
            {
                CompressionGzip => new GZipStream(rawStream, CompressionMode.Decompress),
                CompressionZlib => new ZLibStream(rawStream, CompressionMode.Decompress),
                CompressionNone => rawStream,
                _ => throw new NotSupportedException($"Unsupported chunk compression: {compressionType}"),
            };

            var doc = new NbtDocument();
            doc.Load(decompressed);
            return doc;
        }
        catch
        {
            return null;
        }
    }

    private static byte[] WriteChunkZlib(NbtDocument doc)
    {
        using var outStream = new MemoryStream();
        outStream.WriteByte(CompressionZlib);
        using (var zlib = new ZLibStream(outStream, CompressionLevel.Optimal, leaveOpen: true))
        {
            doc.Save(zlib);
        }

        return outStream.ToArray();
    }
}
