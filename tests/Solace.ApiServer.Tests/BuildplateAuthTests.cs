using Solace.ApiServer.Utils;

namespace Solace.ApiServer.Tests;

public sealed class BuildplateAuthTests
{
    [Test]
    public async Task IsJoinCodeValid_AcceptsMatchingInstanceId()
    {
        var instanceId = Guid.NewGuid();

        await Assert.That(BuildplateInstanceRequestHandler.IsJoinCodeValid(instanceId, instanceId.ToString())).IsTrue();
        await Assert.That(BuildplateInstanceRequestHandler.IsJoinCodeValid(instanceId, instanceId.ToString().ToUpperInvariant())).IsTrue();
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("   ")]
    [Arguments("not-a-guid")]
    [Arguments("00000000-0000-0000-0000-000000000000")]
    public async Task IsJoinCodeValid_RejectsMissingOrInvalidJoinCodes(string? joinCode)
    {
        var instanceId = Guid.NewGuid();

        await Assert.That(BuildplateInstanceRequestHandler.IsJoinCodeValid(instanceId, joinCode)).IsFalse();
    }

    [Test]
    public async Task IsJoinCodeValid_RejectsDifferentInstanceId()
    {
        var instanceId = Guid.NewGuid();
        var otherInstanceId = Guid.NewGuid();

        await Assert.That(BuildplateInstanceRequestHandler.IsJoinCodeValid(instanceId, otherInstanceId.ToString())).IsFalse();
    }
}
