using SkiaSharp;

namespace Solace.TileRenderer.Wkb;

internal sealed class LinearRing
{
    public LinearRing(Point[] points)
    {
        Points = points;
    }

    public Point[] Points { get; }

    public static LinearRing Load(BinaryReader reader)
    {
        var numPoints = Constants.ReadBoundedCount(reader, minBytesPerElement: 16, "LinearRing points");
        var points = new Point[numPoints];

        for (var i = 0; i < numPoints; i++)
        {
            points[i] = Point.Load(reader);
        }

        return new LinearRing(points);
    }

    public void Render(SKCanvas canvas, Tile tile, SKPathBuilder pathBuilder, SKPaint fillPaint)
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
                pathBuilder.MoveTo((float)pixelPoint.X, (float)pixelPoint.Y); // Begin new polygon
            }
            else
            {
                pathBuilder.LineTo((float)pixelPoint.X, (float)pixelPoint.Y);
            }
        }

        pathBuilder.Close(); // Close the path to ensure polygon is sealed
        using var path = pathBuilder.Detach();
        canvas.DrawPath(path, fillPaint);
    }
}
