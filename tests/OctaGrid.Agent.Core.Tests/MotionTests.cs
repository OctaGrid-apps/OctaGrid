using OctaGrid.Extensions.Models;

namespace OctaGrid.Agent.Core.Tests;

public class MotionTests
{
    [Theory]
    [InlineData(MotionAxis.X, 0.1, true)]
    [InlineData(MotionAxis.Y, -50, true)]
    [InlineData(MotionAxis.Z, -10, true)]
    [InlineData(MotionAxis.Z, 50, false)]
    [InlineData(MotionAxis.X, 5, false)]
    [InlineData(MotionAxis.X, 0, false)]
    [InlineData(MotionAxis.X, double.NaN, false)]
    [InlineData((MotionAxis)3, 1, false)]
    public void Only_the_listed_distances_are_allowed_and_z_is_capped(MotionAxis axis, double distance, bool allowed) =>
        Assert.Equal(allowed, MotionRules.IsAllowed(axis, distance));

    [Fact]
    public void Only_a_ready_printer_may_be_moved() =>
        Assert.Equal(
            [UniversalPrinterState.Idle, UniversalPrinterState.Cancelled, UniversalPrinterState.Completed, UniversalPrinterState.Failed],
            Enum.GetValues<UniversalPrinterState>().Where(MotionRules.CanMoveIn));
}
