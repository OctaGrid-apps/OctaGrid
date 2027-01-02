using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.Tests;

public class PrinterMotionViewModelTests
{
    private static PrinterMotionViewModel Create(UniversalPrinterState state) =>
        new(Guid.NewGuid(), true, new PrinterPageTabsTests.FakeCommands(), NullLogger.Instance) { State = state };

    [Fact]
    public void The_pad_follows_the_printers_state()
    {
        var motion = Create(UniversalPrinterState.Printing);
        Assert.False(motion.HomeCommand.CanExecute(null));
        Assert.False(motion.MoveCommand.CanExecute("X+"));

        motion.State = UniversalPrinterState.Idle;

        Assert.True(motion.HomeCommand.CanExecute(null));
        Assert.True(motion.MoveCommand.CanExecute("X+"));
    }

    [Fact]
    public void The_pad_is_off_while_the_printer_changes_filament()
    {
        var motion = Create(UniversalPrinterState.Idle);
        var notified = 0;
        motion.HomeCommand.CanExecuteChanged += (_, _) => notified++;

        motion.IsChangingFilament = true;
        Assert.False(motion.HomeCommand.CanExecute(null));
        Assert.False(motion.MoveCommand.CanExecute("X+"));

        motion.IsChangingFilament = false;
        Assert.True(motion.HomeCommand.CanExecute(null));
        Assert.Equal(2, notified);
    }

    [Fact]
    public void The_longest_step_is_not_offered_for_z()
    {
        var motion = Create(UniversalPrinterState.Idle);

        motion.Step = 50;

        Assert.True(motion.MoveCommand.CanExecute("Y-"));
        Assert.False(motion.MoveCommand.CanExecute("Z+"));
    }
}
