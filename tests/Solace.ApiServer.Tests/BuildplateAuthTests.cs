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

    [Test]
    public async Task IsStaleSaveTimestamp_RejectsOutOfOrderSaves()
    {
        var t1 = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddSeconds(5);

        await Assert.That(BuildplateInstanceRequestHandler.IsStaleSaveTimestamp(currentLastModified: t2, candidateTimestamp: t1)).IsTrue();
        await Assert.That(BuildplateInstanceRequestHandler.IsStaleSaveTimestamp(currentLastModified: t2, candidateTimestamp: t2)).IsFalse();
        await Assert.That(BuildplateInstanceRequestHandler.IsStaleSaveTimestamp(currentLastModified: t1, candidateTimestamp: t2)).IsFalse();
    }
}
