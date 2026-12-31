using Microsoft.AspNetCore.Http;
using SkiaSharp;
using Solace.AuthServer.Features.XboxLive.Profile;
using Solace.Db.Earth.Models;

namespace Solace.IntegrationTests;

public sealed class SkinFaceRendererTests
{
    [Test]
    public async Task TryRenderFacePng_CompositesBaseAndOverlayLayers()
    {
        var skinPng = CreateTestSkinPng(
            baseColor: new SKColor(200, 100, 50, 255),
            opaqueOverlayPixel: (x: 1, y: 2, color: new SKColor(10, 20, 240, 255)),
            translucentOverlayPixel: (x: 5, y: 6, color: new SKColor(0, 255, 0, 128))
        );

        var rendered = SkinFaceRenderer.TryRenderFacePng(skinPng, width: 64, height: 64);

        await Assert.That(rendered).IsNotNull();

        using var bitmap = SKBitmap.Decode(rendered);
        await Assert.That(bitmap).IsNotNull();
        await Assert.That(bitmap.Width).IsEqualTo(64);
        await Assert.That(bitmap.Height).IsEqualTo(64);

        // Pixel (0, 0) has transparent overlay -> preserves base color across the entire 8x8 upscaled block
        var baseSample = bitmap.GetPixel(0, 0);
        await Assert.That(baseSample).IsEqualTo(new SKColor(200, 100, 50, 255));

        // Pixel (1, 2) -> upscaled block [8..15, 16..23] has opaque overlay -> replaces base color
        var opaqueSample = bitmap.GetPixel(10, 18);
        await Assert.That(opaqueSample).IsEqualTo(new SKColor(10, 20, 240, 255));

        // Pixel (5, 6) -> upscaled block [40..47, 48..55] has 50% green overlay over (200, 100, 50)
        var blendedSample = bitmap.GetPixel(42, 50);
        await Assert.That(blendedSample.Alpha).IsEqualTo((byte)255);
        await Assert.That(blendedSample.Red).IsBetween((byte)98, (byte)102);
        await Assert.That(blendedSample.Green).IsBetween((byte)176, (byte)180);
        await Assert.That(blendedSample.Blue).IsBetween((byte)23, (byte)27);
    }

    [Test]
    public async Task TryRenderFacePng_ClampsDimensionsAndHandlesInvalidInput()
    {
        var skinPng = CreateTestSkinPng(new SKColor(120, 130, 140, 255));

        var small = SkinFaceRenderer.TryRenderFacePng(skinPng, width: 1, height: 1);
        await Assert.That(small).IsNotNull();
        using (var bitmap = SKBitmap.Decode(small))
        {
            await Assert.That(bitmap.Width).IsEqualTo(SkinFaceRenderer.MinSize);
            await Assert.That(bitmap.Height).IsEqualTo(SkinFaceRenderer.MinSize);
        }

        var large = SkinFaceRenderer.TryRenderFacePng(skinPng, width: 4096, height: 2048);
        await Assert.That(large).IsNotNull();
        using (var bitmap = SKBitmap.Decode(large))
        {
            await Assert.That(bitmap.Width).IsEqualTo(SkinFaceRenderer.MaxSize);
            await Assert.That(bitmap.Height).IsEqualTo(SkinFaceRenderer.MaxSize);
        }

        await Assert.That(SkinFaceRenderer.TryRenderFacePng([])).IsNull();
        await Assert.That(SkinFaceRenderer.TryRenderFacePng("not a png"u8)).IsNull();
    }

    [Test]
    public async Task GetProfilePictureUrl_UsesSkinEndpointWhenUploadedAndDefaultOtherwise()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Scheme = "https";
        httpContext.Request.Host = new HostString("auth.example.com");

        var profileId = Guid.CreateVersion7();
        var profile = new ProfileEF
        {
            Id = profileId,
            WebPortalAccountId = null,
            CreatedDate = DateTimeOffset.UtcNow,
            Username = "Steve",
            SkinImageData = null,
        };

        var defaultUrl = ProfileUtils.GetProfilePictureUrl(profile, httpContext.Request);
        await Assert.That(defaultUrl).IsEqualTo("https://auth.example.com/images/default_pfp.png?v=default");

        var skin1 = CreateTestSkinPng(new SKColor(10, 20, 30, 255));
        profile.SkinImageData = skin1;
        var skinUrl1 = ProfileUtils.GetProfilePictureUrl(profile, httpContext.Request);
        await Assert.That(skinUrl1).StartsWith($"https://auth.example.com/xboxlive/profile/picture/{profileId:D}?v=");

        var skin2 = CreateTestSkinPng(new SKColor(40, 50, 60, 255));
        profile.SkinImageData = skin2;
        var skinUrl2 = ProfileUtils.GetProfilePictureUrl(profile, httpContext.Request);
        await Assert.That(skinUrl2).IsNotEqualTo(skinUrl1);
    }

    internal static byte[] CreateTestSkinPng(
        SKColor baseColor,
        (int x, int y, SKColor color)? opaqueOverlayPixel = null,
        (int x, int y, SKColor color)? translucentOverlayPixel = null)
    {
        using var bitmap = new SKBitmap(64, 64, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        bitmap.Erase(SKColors.Transparent);

        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                bitmap.SetPixel(8 + x, 8 + y, baseColor);
            }
        }

        if (opaqueOverlayPixel is { } opaque)
        {
            bitmap.SetPixel(40 + opaque.x, 8 + opaque.y, opaque.color);
        }

        if (translucentOverlayPixel is { } translucent)
        {
            bitmap.SetPixel(40 + translucent.x, 8 + translucent.y, translucent.color);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }
}
