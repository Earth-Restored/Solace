using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Solace.WebPortal.Common.Features.Players;

namespace Solace.WebPortal.Features.Players;

public static partial class JavaSkinProcessor
{
    public const int MaxSkinFileBytes = 65_536;

    public static async Task<ProcessResult> Process(Stream imageData, SkinType skinType, CancellationToken cancellationToken = default)
    {
        using var bufferedStream = new MemoryStream();
        var buffer = new byte[4096];
        var totalRead = 0;
        while (true)
        {
            var bytesRead = await imageData.ReadAsync(buffer, cancellationToken);
            if (bytesRead == 0)
            {
                break;
            }

            totalRead += bytesRead;
            if (totalRead > MaxSkinFileBytes)
            {
                return $"Skin file is too large (max {MaxSkinFileBytes / 1024} KB)";
            }

            bufferedStream.Write(buffer, 0, bytesRead);
        }

        bufferedStream.Position = 0;

        ImageInfo? imageInfo;
        try
        {
            imageInfo = await Image.IdentifyAsync(bufferedStream, cancellationToken);
        }
        catch (Exception exception) when (exception is UnknownImageFormatException or InvalidImageContentException)
        {
            return "Invalid or unsupported image format";
        }

        if (imageInfo is null)
        {
            return "Invalid or unsupported image format";
        }

        if (imageInfo.Width != 64 || (imageInfo.Height != 64 && imageInfo.Height != 32))
        {
            return $"Invalid image size ({imageInfo.Width}x{imageInfo.Height}), only 64x64 and 64x32 are supported";
        }

        bufferedStream.Position = 0;

        Image<Rgba32> image;
        try
        {
            image = await Image.LoadAsync<Rgba32>(bufferedStream, cancellationToken);
        }
        catch (Exception exception) when (exception is UnknownImageFormatException or InvalidImageContentException)
        {
            return "Invalid or unsupported image format";
        }

        using (image)
        {
            // detect old skin format
            if (image.Size == new Size(64, 32))
            {
                image.Mutate(ctx => ctx.Resize(new ResizeOptions()
                {
                    Size = new Size(64, 64),
                    Mode = ResizeMode.BoxPad,
                    Position = AnchorPositionMode.Top,
                    PadColor = Color.Transparent,
                }));
            }
            else if (image.Size != new Size(64, 64))
            {
                return $"Invalid image size ({image.Size.Width}x{image.Size.Height}), only 64x64 and 64x32 are supported";
            }

            using var pngStream = new MemoryStream();
            await image.SaveAsPngAsync(pngStream, cancellationToken);

            var isSkinSlim = skinType switch
            {
                SkinType.Auto => image[54, 20].A == 0,
                SkinType.Slim => true,
                _ => false
            };

            return (pngStream.ToArray(), isSkinSlim);
        }
    }

    public readonly union ProcessResult(string, (byte[] ImageData, bool IsSkinSlim));
}