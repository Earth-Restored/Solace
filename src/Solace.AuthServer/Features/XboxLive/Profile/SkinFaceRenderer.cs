using SkiaSharp;

namespace Solace.AuthServer.Features.XboxLive.Profile;

public static class SkinFaceRenderer
{
    public const int DefaultSize = 256;
    public const int MinSize = 8;
    public const int MaxSize = 512;

    private const int FaceSize = 8;
    private const int BaseFaceX = 8;
    private const int BaseFaceY = 8;
    private const int OverlayFaceX = 40;
    private const int OverlayFaceY = 8;
    private const int MinSkinWidth = OverlayFaceX + FaceSize;
    private const int MinSkinHeight = BaseFaceY + FaceSize;

    public static byte[]? TryRenderFacePng(ReadOnlySpan<byte> skinPngData, int width = DefaultSize, int height = DefaultSize)
    {
        if (skinPngData.IsEmpty)
        {
            return null;
        }

        using var data = SKData.CreateCopy(skinPngData);
        using var codec = SKCodec.Create(data);
        if (codec is null)
        {
            return null;
        }

        using var skin = SKBitmap.Decode(codec);
        if (skin is null || skin.Width < MinSkinWidth || skin.Height < MinSkinHeight)
        {
            return null;
        }

        Span<SKColor> facePixels = stackalloc SKColor[FaceSize * FaceSize];
        for (var y = 0; y < FaceSize; y++)
        {
            for (var x = 0; x < FaceSize; x++)
            {
                var basePixel = skin.GetPixel(BaseFaceX + x, BaseFaceY + y);
                var overlayPixel = skin.GetPixel(OverlayFaceX + x, OverlayFaceY + y);
                facePixels[(y * FaceSize) + x] = CompositeOver(basePixel, overlayPixel);
            }
        }

        var targetWidth = int.Clamp(width, MinSize, MaxSize);
        var targetHeight = int.Clamp(height, MinSize, MaxSize);

        using var outputBitmap = new SKBitmap(targetWidth, targetHeight, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        for (var y = 0; y < targetHeight; y++)
        {
            var srcY = y * FaceSize / targetHeight;
            for (var x = 0; x < targetWidth; x++)
            {
                var srcX = x * FaceSize / targetWidth;
                outputBitmap.SetPixel(x, y, facePixels[(srcY * FaceSize) + srcX]);
            }
        }

        using var image = SKImage.FromBitmap(outputBitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded?.ToArray();
    }

    private static SKColor CompositeOver(SKColor destination, SKColor source)
    {
        if (source.Alpha is 0)
        {
            return destination;
        }

        if (source.Alpha is byte.MaxValue)
        {
            return source;
        }

        var srcA = source.Alpha / 255f;
        var dstA = destination.Alpha / 255f;
        var outA = srcA + (dstA * (1f - srcA));

        if (outA <= 0f)
        {
            return SKColors.Transparent;
        }

        var invSrcA = 1f - srcA;
        var r = (byte)float.Round(((source.Red * srcA) + (destination.Red * dstA * invSrcA)) / outA);
        var g = (byte)float.Round(((source.Green * srcA) + (destination.Green * dstA * invSrcA)) / outA);
        var b = (byte)float.Round(((source.Blue * srcA) + (destination.Blue * dstA * invSrcA)) / outA);
        var a = (byte)float.Round(outA * 255f);

        return new SKColor(r, g, b, a);
    }
}
