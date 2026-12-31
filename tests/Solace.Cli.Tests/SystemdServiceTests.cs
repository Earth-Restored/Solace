using Solace.Cli.Models;
using Solace.Cli.Services;

namespace Solace.Cli.Tests;

public sealed class SystemdServiceTests
{
    [Test]
    public async Task NormalizeAndValidateServiceName()
    {
        await Assert.That(SystemdService.NormalizeServiceName(null)).IsEqualTo("solace");
        await Assert.That(SystemdService.NormalizeServiceName("  my-solace.service  ")).IsEqualTo("my-solace");
        await Assert.That(SystemdService.IsValidServiceName("solace-prod_1")).IsTrue();
        await Assert.That(SystemdService.IsValidServiceName("../evil")).IsFalse();
        await Assert.That(SystemdService.IsValidServiceName("bad name")).IsFalse();
    }

    [Test]
    public async Task NormalizeAndValidateUpdateSchedule()
    {
        await Assert.That(SystemdService.NormalizeUpdateSchedule(null)).IsEqualTo(SystemdService.DefaultUpdateSchedule);
        await Assert.That(SystemdService.NormalizeUpdateSchedule("03:30")).IsEqualTo("*-*-* 03:30:00");
        await Assert.That(SystemdService.NormalizeUpdateSchedule("23:59:59")).IsEqualTo("*-*-* 23:59:59");
        await Assert.That(SystemdService.NormalizeUpdateSchedule("weekly")).IsEqualTo("weekly");

        await Assert.That(SystemdService.IsValidUpdateSchedule("daily")).IsTrue();
        await Assert.That(SystemdService.IsValidUpdateSchedule("daily\nExecStart=/bin/sh")).IsFalse();
    }

    [Test]
    public async Task GenerateUnitFile_SystemVsUserScope()
    {
        var sysUnit = SystemdService.GenerateUnitFile("/opt/solace", SystemdScope.System, "solace", "/opt/solace/solace", "bitcoder");
        await Assert.That(sysUnit).Contains("Requires=docker.service");
        await Assert.That(sysUnit).Contains("User=bitcoder");
        await Assert.That(sysUnit).Contains("WorkingDirectory=/opt/solace");
        await Assert.That(sysUnit).Contains("ExecStart=/opt/solace/solace start --no-wait");

        var userUnit = SystemdService.GenerateUnitFile("/home/u/solace", SystemdScope.User, "solace-dev", "/home/u/my solace/solace");
        await Assert.That(userUnit).DoesNotContain("Requires=docker.service");
        await Assert.That(userUnit).Contains("Description=Solace Server (solace-dev)");
        await Assert.That(userUnit).Contains("\"/home/u/my solace/solace\" start --no-wait");
    }
}
