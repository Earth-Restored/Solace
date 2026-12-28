using Solace.WebPortal.Client.Features.Seasons;
using Solace.WebPortal.Client.Utils;

namespace Solace.WebPortal.Common.Tests;

public sealed class ClientHelpersTests
{
    [Test]
    public async Task SeasonUtils_ComputeConnectionPath_SameRowAndColumn_ReturnsStraightLine()
    {
        var empty = new HashSet<int>();

        // Same row: index 1 (row 0, col 1) -> index 2 (row 0, col 2)
        var sameRow = SeasonUtils.ComputeConnectionPath(1, 2, empty);
        await Assert.That(sameRow.Count).IsEqualTo(2);

        // Same col: index 1 (row 0, col 1) -> index 4 (row 1, col 1)
        var sameCol = SeasonUtils.ComputeConnectionPath(1, 4, empty);
        await Assert.That(sameCol.Count).IsEqualTo(2);
    }

    [Test]
    public async Task SeasonUtils_ComputeConnectionPath_ClearLPathVsBlockedGutter()
    {
        // Middle col (index 1: r0,c1) -> index 5 (r1,c2): corner is r0,c2 (index 2)
        var clearMiddle = SeasonUtils.ComputeConnectionPath(1, 5, new HashSet<int> { 2 });
        await Assert.That(clearMiddle.Count).IsEqualTo(3);

        var blockedMiddle = SeasonUtils.ComputeConnectionPath(1, 5, new HashSet<int>());
        await Assert.That(blockedMiddle.Count).IsEqualTo(4);

        // Outer col (index 2: r0,c2) -> index 4 (r1,c1): corner is r1,c2 (index 5)
        var clearOuter = SeasonUtils.ComputeConnectionPath(2, 4, new HashSet<int> { 5 });
        await Assert.That(clearOuter.Count).IsEqualTo(3);

        var blockedOuter = SeasonUtils.ComputeConnectionPath(2, 4, new HashSet<int>());
        await Assert.That(blockedOuter.Count).IsEqualTo(4);
    }

    [Test]
    public async Task SeasonUtils_PathToSvg_FormatsInvariantCulture()
    {
        var svg = SeasonUtils.PathToSvg([(57.5, 115.0), (172.5, 230.25)]);
        await Assert.That(svg).IsEqualTo("57.5,115 172.5,230.25");
    }

    [Test]
    public async Task ProgressReportingStream_ReportsCumulativeBytesAcrossReadOverloads()
    {
        var data = new byte[10];
        var reported = new List<long>();
        using var inner = new MemoryStream(data);
        using var stream = new ProgressReportingStream(inner, total => reported.Add(total));

        var buf = new byte[3];
        await Assert.That(stream.Read(buf, 0, 3)).IsEqualTo(3);
        await Assert.That(await stream.ReadAsync(buf.AsMemory(0, 2))).IsEqualTo(2);
        await Assert.That(stream.Read(buf.AsSpan(0, 2))).IsEqualTo(2);
        await Assert.That(stream.ReadByte()).IsNotEqualTo(-1);
#pragma warning disable CA1835 // Intentionally testing byte[] ReadAsync overload
        await Assert.That(await stream.ReadAsync(buf, 0, 3)).IsEqualTo(2);
#pragma warning restore CA1835
        await Assert.That(stream.ReadByte()).IsEqualTo(-1); // EOF should not report

        await Assert.That(reported).IsEquivalentTo([3L, 5L, 7L, 8L, 10L]);
    }
}
