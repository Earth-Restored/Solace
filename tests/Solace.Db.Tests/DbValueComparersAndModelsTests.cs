using System.IO.Compression;
using System.Numerics;
using Microsoft.Extensions.Hosting;
using Solace.Common;
using Solace.Db.Migrator.Core;
using Solace.Db.Setup;
using Solace.WebPortal.Data;
using Solace.WebPortal.Utils;

namespace Solace.Db.Tests;

public sealed class DbValueComparersAndModelsTests
{
    private sealed class MutableItem(string name) : IEquatable<MutableItem>, ICloneable<MutableItem>
    {
        public string Name { get; set; } = name;
        public MutableItem DeepCopy() => new(Name);
        public bool Equals(MutableItem? other) => other is not null && string.Equals(Name, other.Name, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is MutableItem other && Equals(other);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Name);
    }

    [Test]
    public async Task ListValueComparer_EqualityHashAndDeepCopyIsolation()
    {
        var comparer = new ListValueComparer<MutableItem>();
        var list1 = new List<MutableItem> { new("a"), new("b") };
        var list2 = new List<MutableItem> { new("a"), new("b") };
        var list3 = new List<MutableItem> { new("a"), new("c") };

        await Assert.That(comparer.Equals(list1, list2)).IsTrue();
        await Assert.That(comparer.Equals(list1, list3)).IsFalse();
        await Assert.That(comparer.GetHashCode(list1)).IsEqualTo(comparer.GetHashCode(list2));

        var snapshot = comparer.Snapshot(list1);
        list1[0].Name = "mutated";
        await Assert.That(snapshot[0].Name).IsEqualTo("a");
    }

    [Test]
    public async Task StringDictionaryValueComparer_OrderIndependentAndDeepCopyIsolation()
    {
        var comparer = new StringDictionaryValueComparer<MutableItem>();
        var d1 = new Dictionary<string, MutableItem>(StringComparer.Ordinal) { ["k1"] = new("v1"), ["k2"] = new("v2") };
        var d2 = new Dictionary<string, MutableItem>(StringComparer.Ordinal) { ["k2"] = new("v2"), ["k1"] = new("v1") };

        await Assert.That(comparer.Equals(d1, d2)).IsTrue();
        await Assert.That(comparer.GetHashCode(d1)).IsEqualTo(comparer.GetHashCode(d2));

        var snapshot = comparer.Snapshot(d1);
        d1["k1"].Name = "changed";
        await Assert.That(snapshot["k1"].Name).IsEqualTo("v1");
    }

    [Test]
    public async Task StringStringDictionaryValueComparer_OrderIndependentAndIsolated()
    {
        var comparer = new StringStringDictionaryValueComparer();
        var d1 = new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Hi", ["cs"] = "Ahoj" };
        var d2 = new Dictionary<string, string>(StringComparer.Ordinal) { ["cs"] = "Ahoj", ["en"] = "Hi" };

        await Assert.That(comparer.Equals(d1, d2)).IsTrue();
        await Assert.That(comparer.GetHashCode(d1)).IsEqualTo(comparer.GetHashCode(d2));

        var snapshot = comparer.Snapshot(d1);
        d1["en"] = "Changed";
        await Assert.That(snapshot["en"]).IsEqualTo("Hi");
    }

    [Test]
    public async Task BuildplatePreviewEF_BoundsMinAndMax_PreserveAllThreeCoordinates()
    {
        var min = new Vector3(1.5f, 2.5f, 3.5f);
        var max = new Vector3(10.5f, 20.5f, 30.5f);

        var entity = new BuildplatePreviewEF
        {
            BuildplateId = Guid.NewGuid(),
            PlayerId = Guid.Empty,
            PreviewData = [1, 2, 3],
            BoundsMin = min,
            BoundsMax = max,
        };

        await Assert.That(entity.BoundsMin).IsEqualTo(min);
        await Assert.That(entity.BoundsMax).IsEqualTo(max);
        await Assert.That(entity.BoundsMinX).IsEqualTo(1.5f);
        await Assert.That(entity.BoundsMaxX).IsEqualTo(10.5f);
        await Assert.That(entity.IsTemplate).IsTrue();
    }

    [Test]
    public async Task LongIdGenerator_GeneratesUniquePositiveIdsUnderConcurrency()
    {
        var results = new long[2000];
        Parallel.For(0, results.Length, i => results[i] = LongIdGenerator.NextId());

        await Assert.That(results.All(id => id > 0)).IsTrue();
        await Assert.That(results.Distinct().Count()).IsEqualTo(results.Length);
    }

    [Test]
    public async Task DbSetupHost_ConfigureServices_MissingConnectionString_ThrowsInvalidOperationException()
    {
        var builder = Host.CreateApplicationBuilder();
        Action action = () => DbSetupHost.ConfigureServices(builder);

        await Assert.That(action).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task SolaceMigrationEngine_ZipSlipArchive_ThrowsIOException()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("../evil.txt");
            using var stream = entry.Open();
            stream.Write([1, 2, 3]);
        }

        ms.Position = 0;
        var engine = new SolaceMigrationEngine();
        var options = new SolaceMigrationOptions
        {
            OldPath = "/tmp/unused",
            PostgresPassword = "postgres",
            ObjectStoreEndpoint = "http://127.0.0.1:5052",
        };

        await Assert.That(() => engine.MigrateFromZipArchiveAsync(ms, options)).Throws<IOException>();
    }
}
