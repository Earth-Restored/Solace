namespace Solace.TileRenderer.Wkb;

internal static class Constants
{
    public const uint WkbSRID = 0x20000000;

    public static int ReadBoundedCount(BinaryReader reader, int minBytesPerElement, string elementName)
    {
        var count = reader.ReadInt32();
        if (count < 0)
        {
            throw new InvalidDataException($"Invalid negative WKB {elementName} count: {count}.");
        }

        var stream = reader.BaseStream;
        if (stream.CanSeek)
        {
            var remainingBytes = stream.Length - stream.Position;
            if ((long)count * minBytesPerElement > remainingBytes)
            {
                throw new InvalidDataException($"WKB {elementName} count {count} exceeds remaining stream bytes ({remainingBytes}).");
            }
        }

        return count;
    }
}
