using SkiaSharp;

namespace Solace.TileRenderer.Wkb;

internal sealed class WKBMultiPolygon : IWKBObject
{
    public WKBMultiPolygon(bool byteOrder, uint wkbType, uint srid, WKBPolygon[] wkbPolygons)
    {
        ByteOrder = byteOrder;
        WkbType = wkbType;
        Srid = srid;
        WKBPolygons = wkbPolygons;
    }

    public bool ByteOrder { get; }

    public uint WkbType { get; }

    public uint Srid { get; }

    public WKBPolygon[] WKBPolygons { get; }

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

        var numWKBPolygons = Constants.ReadBoundedCount(reader, minBytesPerElement: 9, "MultiPolygon geometries");
        var wkbPolygons = new WKBPolygon[numWKBPolygons];
        for (var i = 0; i < numWKBPolygons; i++)
        {
            wkbPolygons[i] = (WKBPolygon)WKBPolygon.Load(reader);
        }

        return new WKBMultiPolygon(byteOrder, wkbType, srid, wkbPolygons);
    }

    public void Render(SKCanvas canvas, Tile tile, SKPathBuilder pathBuilder, SKPaint fillPaint, SKPaint strokePaint)
    {
        for (var i = 0; i < WKBPolygons.Length; i++)
        {
            WKBPolygons[i].Render(canvas, tile, pathBuilder, fillPaint, strokePaint);
        }
    }
}
