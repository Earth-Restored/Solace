using SkiaSharp;

namespace Solace.TileRenderer.Wkb;

internal sealed class WKBLineString : IWKBObject
{
    public WKBLineString(bool byteOrder, uint wkbType, uint srid, Point[] points)
    {
        ByteOrder = byteOrder;
        WkbType = wkbType;
        Srid = srid;
        Points = points;
    }

    public bool ByteOrder { get; } // 1=little-endian
    public uint WkbType { get; }
    public uint Srid { get; }
    public Point[] Points { get; }

    public static IWKBObject Load(BinaryReader reader)
    {
        var byteOrder = reader.ReadByte() is 1;
        if (byteOrder != BitConverter.IsLittleEndian)
        {
            throw new NotImplementedException(); // todo
        }

        var wkbType = reader.ReadUInt32();

        uint srid = 0;
        if ((wkbType & Constants.WkbSRID) is not 0)
        {
            srid = reader.ReadUInt32();
        }

        var numPoints = Constants.ReadBoundedCount(reader, minBytesPerElement: 16, "LineString points");
        var points = new Point[numPoints];
        for (var i = 0; i < numPoints; i++)
        {
            points[i] = Point.Load(reader);
        }

        return new WKBLineString(byteOrder, wkbType, srid, points);
    }

    public void Render(SKCanvas canvas, Tile tile, SKPathBuilder pathBuilder, SKPaint fillPaint, SKPaint strokePaint)
    {
        if (Points.Length is 0)
        {
            return;
        }

        pathBuilder.Reset();

        for (var i = 0; i < Points.Length; i++)
        {
            var pixelPoint = tile.ToLocalPixel(Points[i]);

            if (i is 0)
            {
                pathBuilder.MoveTo((float)pixelPoint.X, (float)pixelPoint.Y);
            }
            else
            {
                pathBuilder.LineTo((float)pixelPoint.X, (float)pixelPoint.Y);
            }
        }

        using var path = pathBuilder.Detach();
        canvas.DrawPath(path, strokePaint);
    }
}
