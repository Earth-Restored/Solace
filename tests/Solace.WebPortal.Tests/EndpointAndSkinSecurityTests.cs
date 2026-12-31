using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Players;
using Solace.WebPortal.Features.Buildplates;
using Solace.WebPortal.Features.Players;
using Solace.WebPortal.Features.Store.Items;

namespace Solace.WebPortal.Tests;

public sealed class EndpointAndSkinSecurityTests
{
    [Test]
    public async Task StoreItemEndpoints_RequireEditStorePolicy()
    {
        var createAuth = typeof(CreateItem).GetCustomAttribute<AuthorizeAttribute>();
        var updateAuth = typeof(UpdateItem).GetCustomAttribute<AuthorizeAttribute>();
        var deleteAuth = typeof(DeleteItem).GetCustomAttribute<AuthorizeAttribute>();

        await Assert.That(createAuth?.Policy).IsEqualTo(Permissions.EditStore);
        await Assert.That(updateAuth?.Policy).IsEqualTo(Permissions.EditStore);
        await Assert.That(deleteAuth?.Policy).IsEqualTo(Permissions.EditStore);
    }

    [Test]
    public async Task GetPreview_RequiresAuthentication()
    {
        var previewAuth = typeof(GetPreview).GetCustomAttribute<AuthorizeAttribute>();
        await Assert.That(previewAuth).IsNotNull();
    }

    [Test]
    public async Task JavaSkinProcessor_RejectsOversizedPayload()
    {
        using var oversized = new MemoryStream(new byte[JavaSkinProcessor.MaxSkinFileBytes + 1]);
        var result = await JavaSkinProcessor.Process(oversized, SkinType.Auto);

        await Assert.That(result.Value).IsTypeOf<string>();
        await Assert.That((string)result.Value!).Contains("too large");
    }

    [Test]
    public async Task JavaSkinProcessor_RejectsMalformedImage()
    {
        using var garbage = new MemoryStream("not a valid image"u8.ToArray());
        var result = await JavaSkinProcessor.Process(garbage, SkinType.Auto);

        await Assert.That(result.Value).IsTypeOf<string>();
        await Assert.That((string)result.Value!).Contains("Invalid");
    }

    [Test]
    public async Task JavaSkinProcessor_RejectsInvalidDimensions()
    {
        using var stream = new MemoryStream();
        using (var largeImage = new Image<Rgba32>(128, 128))
        {
            await largeImage.SaveAsPngAsync(stream);
        }

        stream.Position = 0;
        var result = await JavaSkinProcessor.Process(stream, SkinType.Auto);

        await Assert.That(result.Value).IsTypeOf<string>();
        await Assert.That((string)result.Value!).Contains("128x128");
    }

    [Test]
    public async Task JavaSkinProcessor_AcceptsValid64x64Skin()
    {
        using var stream = new MemoryStream();
        using (var validImage = new Image<Rgba32>(64, 64))
        {
            await validImage.SaveAsPngAsync(stream);
        }

        stream.Position = 0;
        var result = await JavaSkinProcessor.Process(stream, SkinType.Auto);

        await Assert.That(result.Value is (byte[], bool)).IsTrue();
    }
}
