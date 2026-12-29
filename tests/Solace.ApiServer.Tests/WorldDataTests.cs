using System.IO.Compression;
using Microsoft.Extensions.Logging.Abstractions;
using Solace.Buildplate.Model;

namespace Solace.ApiServer.Tests;

public sealed class WorldDataTests
{
    [Test]
    public async Task LoadFromZipAsync_RejectsEntryExceedingDecompressedLimit()
    {
        using var zipStream = new MemoryStream();
        using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("region/r.0.0.mca", CompressionLevel.SmallestSize);
            using var entryStream = entry.Open();
            var chunk = new byte[1024 * 1024];
            for (var index = 0; index < 17; index++)
            {
                entryStream.Write(chunk, 0, chunk.Length);
            }
        }

        zipStream.Position = 0;
        var loaded = await WorldData.LoadFromZipAsync(zipStream, NullLogger.Instance);

        await Assert.That(loaded).IsNull();
    }
}
