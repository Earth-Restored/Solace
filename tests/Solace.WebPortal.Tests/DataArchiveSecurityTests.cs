using System.IO.Compression;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Solace.WebPortal.Common;
using Solace.WebPortal.Features.Data;

namespace Solace.WebPortal.Tests;

public sealed class DataArchiveSecurityTests
{
    [Test]
    public async Task DataEndpoints_RequireExpectedPermissions()
    {
        await Assert.That(typeof(ExportData).GetCustomAttribute<AuthorizeAttribute>()?.Policy).IsEqualTo(Permissions.ExportData);
        await Assert.That(typeof(ImportData).GetCustomAttribute<AuthorizeAttribute>()?.Policy).IsEqualTo(Permissions.EditData);
        await Assert.That(typeof(DeleteAll).GetCustomAttribute<AuthorizeAttribute>()?.Policy).IsEqualTo(Permissions.EditData);
    }

    [Test]
    public async Task ValidatePgRestoreToc_AllowsStandardSchemaAndDataEntries()
    {
        const string validToc = """
            ; Archive created at 2026-01-01 00:00:00 UTC
            3; 2615 2200 SCHEMA - public postgres
            215; 1259 16385 TABLE public Profiles postgres
            216; 1259 16390 SEQUENCE public AspNetUsers_Id_seq postgres
            217; 0 0 SEQUENCE OWNED BY public AspNetUsers_Id_seq postgres
            3456; 0 16385 TABLE DATA public Profiles postgres
            3300; 2606 16400 CONSTRAINT public Profiles PK_Profiles postgres
            3301; 2606 16401 FK CONSTRAINT public StackableItems FK_StackableItems_Profiles postgres
            3302; 1259 16402 INDEX public IX_Profiles_Name postgres
            """;

        DataArchiveService.ValidatePgRestoreToc(validToc);
        await Task.CompletedTask;
    }

    [Test]
    public async Task ValidatePgRestoreToc_RejectsDangerousObjectTypes()
    {
        string[] dangerousTocs =
        [
            "400; 1255 16500 FUNCTION public evil_exec() postgres",
            "401; 1255 16501 PROCEDURE public evil_proc() postgres",
            "402; 2620 16502 TRIGGER public evil_trig postgres",
            "403; 3466 16503 EVENT TRIGGER - evil_evt postgres",
            "404; 3079 16504 EXTENSION - plpython3u postgres",
            "405; 2618 16505 RULE public evil_rule postgres",
        ];

        foreach (var toc in dangerousTocs)
        {
            await Assert.That(() => DataArchiveService.ValidatePgRestoreToc(toc)).Throws<InvalidDataException>();
        }
    }

    [Test]
    public async Task ExtractArchiveSafelyAsync_RejectsUnexpectedEntriesAndTraversal()
    {
        var tempDir = Directory.CreateTempSubdirectory("solace-archive-test-");
        try
        {
            var zipPath = Path.Combine(tempDir.FullName, "bad.zip");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("../escape.txt");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("escaped");
            }

            var extractDir = Path.Combine(tempDir.FullName, "out");
            Directory.CreateDirectory(extractDir);

            await Assert.That(async () =>
                await DataArchiveService.ExtractArchiveSafelyAsync(zipPath, extractDir, maxTotalBytes: 1024 * 1024, maxEntryCount: 100, CancellationToken.None))
                .Throws<InvalidDataException>();
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Test]
    public async Task ExtractArchiveSafelyAsync_EnforcesMaxExtractedBytes()
    {
        var tempDir = Directory.CreateTempSubdirectory("solace-archive-bomb-");
        try
        {
            var zipPath = Path.Combine(tempDir.FullName, "large.zip");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("manifest.json");
                using var stream = entry.Open();
                stream.Write(new byte[2048]);
            }

            var extractDir = Path.Combine(tempDir.FullName, "out");
            Directory.CreateDirectory(extractDir);

            await Assert.That(async () =>
                await DataArchiveService.ExtractArchiveSafelyAsync(zipPath, extractDir, maxTotalBytes: 1024, maxEntryCount: 100, CancellationToken.None))
                .Throws<InvalidDataException>();
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }
}
