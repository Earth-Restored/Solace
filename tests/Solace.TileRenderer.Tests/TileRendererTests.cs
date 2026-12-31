using Google.Protobuf;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Solace.TileRenderer.Vector;
using Solace.TileRenderer.Wkb;
using Tile = Solace.TileRenderer.Wkb.Tile;

namespace Solace.TileRenderer.Tests;

public sealed class TileRendererTests
{
    private sealed class StubTileDataSource(Func<Tile, List<List<IWKBObject>>> factory) : ITileDataSource
    {
        public string GetTagMapJson(StaticData.TileRenderer tileRenderer)
            => "{}";

        public async Task<List<List<IWKBObject>>> GetTileAsync(RenderContext context, int zoom, int tileX, int tileY, ILogger logger, CancellationToken cancellationToken = default)
            => factory(new Tile(new Point(tileX, tileY), zoom, 128));

        public void Dispose()
        {
        }
    }

    [Test]
    public async Task Point_ArithmeticAndBinaryLoading()
    {
        var a = new Point(10, 20);
        var b = new Point(2, 5);

        await Assert.That((a + b).X).IsEqualTo(12);
        await Assert.That((a - b).Y).IsEqualTo(15);
        await Assert.That((a * 2).X).IsEqualTo(20);
        await Assert.That((a / 2).Y).IsEqualTo(10);

        using var ms = new MemoryStream();
        using (var writer = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(123.5);
            writer.Write(-45.25);
        }

        ms.Position = 0;
        using var reader = new BinaryReader(ms);
        var loaded = Point.Load(reader);
        await Assert.That(loaded.X).IsEqualTo(123.5);
        await Assert.That(loaded.Y).IsEqualTo(-45.25);
    }

    [Test]
    public async Task WkbLineString_And_WkbPolygon_LoadFromBinary()
    {
        // Little-endian WKBLineString with 2 points
        using var lineMs = new MemoryStream();
        using (var w = new BinaryWriter(lineMs, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write((byte)1); // little-endian
            w.Write(2u); // LineString
            w.Write(2); // numPoints
            w.Write(1.0); w.Write(2.0);
            w.Write(3.0); w.Write(4.0);
        }

        lineMs.Position = 0;
        using var lineReader = new BinaryReader(lineMs);
        var line = (WKBLineString)WKBLineString.Load(lineReader);
        await Assert.That(line.Points.Length).IsEqualTo(2);
        await Assert.That(line.Points[1].X).IsEqualTo(3.0);

        // Little-endian WKBPolygon with 1 ring of 4 points + SRID flag
        using var polyMs = new MemoryStream();
        using (var w = new BinaryWriter(polyMs, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write((byte)1);
            w.Write(3u | Constants.WkbSRID);
            w.Write(3857u); // SRID
            w.Write(1); // numRings
            w.Write(4); // numPoints
            w.Write(0.0); w.Write(0.0);
            w.Write(10.0); w.Write(0.0);
            w.Write(10.0); w.Write(10.0);
            w.Write(0.0); w.Write(0.0);
        }

        polyMs.Position = 0;
        using var polyReader = new BinaryReader(polyMs);
        var poly = (WKBPolygon)WKBPolygon.Load(polyReader);
        await Assert.That(poly.Srid).IsEqualTo(3857u);
        await Assert.That(poly.Rings.Length).IsEqualTo(1);
        await Assert.That(poly.Rings[0].Points.Length).IsEqualTo(4);
    }

    [Test]
    public async Task VectorTileRenderer_RendersWaterPolygonIntoExpectedGrayscalePixels()
    {
        const string tagMapJson = """{"natural":{"water":"WATER","unknown_val":"INVALID_LAYER"}}""";
        var renderer = VectorTileRenderer.Create(tagMapJson, NullLogger.Instance);

        var dataSource = new StubTileDataSource(tile =>
        {
            var layers = new List<List<IWKBObject>>((int)RenderLayer.LAYER_NONE);
            for (var i = 0; i < (int)RenderLayer.LAYER_NONE; i++)
            {
                layers.Add([]);
            }

            // Cover the entire tile bounds with a WATER polygon
            var min = TileUtils.SlippyToSphereMerc(tile.Slippy, tile.Zoom);
            var max = TileUtils.SlippyToSphereMerc(new Point(tile.Slippy.X + 1, tile.Slippy.Y + 1), tile.Zoom);
            var ring = new LinearRing([
                new Point(min.X, min.Y),
                new Point(max.X, min.Y),
                new Point(max.X, max.Y),
                new Point(min.X, max.Y),
                new Point(min.X, min.Y),
            ]);
            layers[(int)RenderLayer.LAYER_WATER].Add(new WKBPolygon(true, 3, 3857, [ring]));
            return layers;
        });

        using var bitmap = new SKBitmap(128, 128);
        using var canvas = new SKCanvas(bitmap);
        await renderer.RenderAsync(dataSource, canvas, tileX: 35210, tileY: 21495, zoom: 16, NullLogger.Instance);

        var centerPixel = bitmap.GetPixel(64, 64);
        await Assert.That(centerPixel.Red).IsEqualTo((byte)AreaType.WATER);
        await Assert.That(centerPixel.Green).IsEqualTo((byte)AreaType.WATER);
        await Assert.That(centerPixel.Blue).IsEqualTo((byte)AreaType.WATER);
    }

    [Test]
    public async Task TileSourceValidation_RejectsSsrfAndInvalidTileUrls()
    {
        await Assert.That(TileSourceValidation.TryValidateTileJsonUrl("https://tiles.openfreemap.org/planet", out var publicUri, out _)).IsTrue();
        await Assert.That(publicUri).IsNotNull();

        await Assert.That(TileSourceValidation.TryValidateTileJsonUrl("file:///etc/passwd", out _, out _)).IsFalse();
        await Assert.That(TileSourceValidation.TryValidateTileJsonUrl("ftp://tiles.example.com/planet", out _, out _)).IsFalse();

        // Valid remote tile template
        await Assert.That(TileSourceValidation.TryValidateTileTemplateUrl("https://tiles.openfreemap.org/planet/2026/{z}/{x}/{y}.pbf", publicUri!, out _, out _)).IsTrue();

        // Same-host local tile server is allowed when TileJsonUrl itself points to it
        await Assert.That(TileSourceValidation.TryValidateTileJsonUrl("http://127.0.0.1:8080/tiles.json", out var localUri, out _)).IsTrue();
        await Assert.That(TileSourceValidation.TryValidateTileTemplateUrl("http://127.0.0.1:8080/tiles/{z}/{x}/{y}.pbf", localUri!, out _, out _)).IsTrue();

        // SSRF targets from a public TileJsonUrl are rejected
        await Assert.That(TileSourceValidation.TryValidateTileTemplateUrl("https://169.254.169.254/latest/meta-data/{z}/{x}/{y}", publicUri!, out _, out _)).IsFalse();
        await Assert.That(TileSourceValidation.TryValidateTileTemplateUrl("https://127.0.0.1:5000/{z}/{x}/{y}", publicUri!, out _, out _)).IsFalse();
        await Assert.That(TileSourceValidation.TryValidateTileTemplateUrl("https://localhost:5000/{z}/{x}/{y}", publicUri!, out _, out _)).IsFalse();
        await Assert.That(TileSourceValidation.TryValidateTileTemplateUrl("https://10.0.0.5/{z}/{x}/{y}", publicUri!, out _, out _)).IsFalse();
        await Assert.That(TileSourceValidation.TryValidateTileTemplateUrl("https://[::1]/{z}/{x}/{y}", publicUri!, out _, out _)).IsFalse();

        // Template placeholders in host, protocol downgrade, and invalid format indices are rejected
        await Assert.That(TileSourceValidation.TryValidateTileTemplateUrl("https://169.254.{x}.{y}/tile", publicUri!, out _, out _)).IsFalse();
        await Assert.That(TileSourceValidation.TryValidateTileTemplateUrl("http://cdn.example.com/{z}/{x}/{y}.pbf", publicUri!, out _, out _)).IsFalse();
        await Assert.That(TileSourceValidation.TryValidateTileTemplateUrl("https://tiles.openfreemap.org/{99}/{x}/{y}.pbf", publicUri!, out _, out _)).IsFalse();
    }

    [Test]
    public async Task TileSourceValidation_RedactsConnectionStringPasswords()
    {
        var validRedacted = TileSourceValidation.RedactConnectionString("Host=localhost;Username=osm;Password=MySuperSecret;Database=gis");
        await Assert.That(validRedacted).DoesNotContain("MySuperSecret");
        await Assert.That(validRedacted).Contains("Host=localhost");

        var malformedRedacted = TileSourceValidation.RedactConnectionString("Host=localhost;Password=LeakMeNot;BadKeyWithoutValue");
        await Assert.That(malformedRedacted).DoesNotContain("LeakMeNot");
        await Assert.That(malformedRedacted).Contains("Password=***");

        var uriRedacted = TileSourceValidation.RedactConnectionString("postgres://osmuser:TopSecretPass@db.example.com:5432/gis");
        await Assert.That(uriRedacted).DoesNotContain("TopSecretPass");
        await Assert.That(uriRedacted).Contains("postgres://osmuser:***@db.example.com:5432/gis");
    }

    [Test]
    public async Task WkbReaders_RejectUnboundedAndNegativeCounts()
    {
        // WKBLineString claiming 100,000,000 points with 0 remaining bytes
        using var lineMs = new MemoryStream();
        using (var w = new BinaryWriter(lineMs, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write((byte)1);
            w.Write(2u);
            w.Write(100_000_000);
        }

        lineMs.Position = 0;
        using var lineReader = new BinaryReader(lineMs);
        await Assert.ThrowsAsync<InvalidDataException>(() => Task.FromResult(WKBLineString.Load(lineReader)));

        // WKBPolygon claiming negative ring count
        using var polyMs = new MemoryStream();
        using (var w = new BinaryWriter(polyMs, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write((byte)1);
            w.Write(3u);
            w.Write(-5);
        }

        polyMs.Position = 0;
        using var polyReader = new BinaryReader(polyMs);
        await Assert.ThrowsAsync<InvalidDataException>(() => Task.FromResult(WKBPolygon.Load(polyReader)));

        // WKBMultiPolygon claiming 50,000,000 polygons with 0 remaining bytes
        using var multiPolyMs = new MemoryStream();
        using (var w = new BinaryWriter(multiPolyMs, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write((byte)1);
            w.Write(6u);
            w.Write(50_000_000);
        }

        multiPolyMs.Position = 0;
        using var multiPolyReader = new BinaryReader(multiPolyMs);
        await Assert.ThrowsAsync<InvalidDataException>(() => Task.FromResult(WKBMultiPolygon.Load(multiPolyReader)));
    }

    [Test]
    public async Task MapboxTileReader_RejectsUnboundedCommandCounts()
    {
        // Craft an MVT tile with a LineString whose LineTo count is 100,000,000 but has no coordinates
        var pbTile = new global::VectorTile.Tile();
        var pbLayer = new global::VectorTile.Tile.Types.Layer
        {
            Version = 2,
            Name = "test",
            Extent = 4096,
        };
        var pbFeature = new global::VectorTile.Tile.Types.Feature
        {
            Type = global::VectorTile.Tile.Types.GeomType.Linestring,
        };
        // MoveTo(1) = (1 << 3) | 1 = 9, dx=0, dy=0, LineTo(100_000_000) = (100_000_000 << 3) | 2
        pbFeature.Geometry.Add(9u);
        pbFeature.Geometry.Add(0u);
        pbFeature.Geometry.Add(0u);
        pbFeature.Geometry.Add((100_000_000u << 3) | 2u);
        pbLayer.Features.Add(pbFeature);
        pbTile.Layers.Add(pbLayer);

        using var ms = new MemoryStream();
        pbTile.WriteTo(ms);
        ms.Position = 0;

        var reader = new MapboxTileReader();
        var tileDef = new Vector.Tile(0, 0, 0);
        await Assert.ThrowsAsync<InvalidDataException>(() => Task.FromResult(reader.Read(ms, tileDef)));

        // Craft an MVT tile with MoveTo(100_000_000) for a Point geometry
        var pbPointTile = new global::VectorTile.Tile();
        var pbPointLayer = new global::VectorTile.Tile.Types.Layer
        {
            Version = 2,
            Name = "pts",
            Extent = 4096,
        };
        var pbPointFeature = new global::VectorTile.Tile.Types.Feature
        {
            Type = global::VectorTile.Tile.Types.GeomType.Point,
        };
        pbPointFeature.Geometry.Add((100_000_000u << 3) | 1u);
        pbPointLayer.Features.Add(pbPointFeature);
        pbPointTile.Layers.Add(pbPointLayer);

        using var ms2 = new MemoryStream();
        pbPointTile.WriteTo(ms2);
        ms2.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(() => Task.FromResult(reader.Read(ms2, tileDef)));
    }
}
