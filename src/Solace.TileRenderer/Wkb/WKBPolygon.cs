using SkiaSharp;

namespace Solace.TileRenderer.Wkb;

internal sealed class WKBPolygon : IWKBObject
{
    public WKBPolygon(bool byteOrder, uint wkbType, uint srid, LinearRing[] rings)
    {
        ByteOrder = byteOrder;
        WkbType = wkbType;
        Srid = srid;
        Rings = rings;
    }

    public bool ByteOrder { get; }

    public uint WkbType { get; }

    public uint Srid { get; }

    public LinearRing[] Rings { get; }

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

        var numRings = Constants.ReadBoundedCount(reader, minBytesPerElement: 4, "Polygon rings");
        var rings = new LinearRing[numRings];
        for (var i = 0; i < numRings; i++)
        {
            rings[i] = LinearRing.Load(reader);
        }

        return new WKBPolygon(byteOrder, wkbType, srid, rings);
    }

    public void Render(SKCanvas canvas, Tile tile, SKPathBuilder pathBuilder, SKPaint fillPaint, SKPaint strokePaint)
    {
        for (var i = 0; i < Rings.Length; i++)
        {
            Rings[i].Render(canvas, tile, pathBuilder, fillPaint);
        }
    }
}
