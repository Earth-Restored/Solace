using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Solace.TileRenderer.Wkb;

namespace Solace.TileRenderer.Tests;

public sealed class TileRendererTests
{
    private sealed class StubTileDataSource(Func<Tile, List<List<IWKBObject>>> factory) : ITileDataSource
    {
        public string GetTagMapJson(StaticData.TileRenderer tileRenderer) => "{}";
        public Task<List<List<IWKBObject>>> GetTileAsync(RenderContext context, int zoom, int tileX, int tileY, ILogger logger, CancellationToken cancellationToken = default)
            => Task.FromResult(factory(new Tile(new Point(tileX, tileY), zoom, 128)));
        public void Dispose() { }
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
}
