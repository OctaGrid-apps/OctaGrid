using OctaGrid.Client.Controls.Dialogs;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Agents;

namespace OctaGrid.Client.Tests;

/// <summary>A dialog that closes cancels the work it started, so nothing keeps running for a dialog nobody sees.</summary>
[Collection(UiCollection.Name)]
public class DialogCancellationTests
{
    // Shows the view model as the content of an overlay dialog; the task completes when the dialog closes.
    private static Task<object?> InDialog(IDialogParticipant viewModel)
    {
        var closed = new TaskCompletionSource<object?>();
        var dialog = new OverlayDialog(closed);
        dialog.SetValue(DialogManager.RegisterProperty, viewModel);
        return closed.Task;
    }

    // Holds a call until its token is cancelled, and says when it started and which token it got.
    private sealed class PendingCall
    {
        private readonly TaskCompletionSource _started = new();

        public CancellationToken Token { get; private set; }

        public Task Started => _started.Task;

        public async Task WaitAsync(CancellationToken cancellationToken)
        {
            Token = cancellationToken;
            _started.SetResult();
            await new TaskCompletionSource().Task.WaitAsync(cancellationToken);
        }
    }

    [Fact]
    public async Task Closing_the_extensions_dialog_cancels_a_running_install_without_reporting_an_error()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var agents = new AgentExtensionsTests.FakeAgents();
            agents.Add(Guid.NewGuid(), "Workshop", new AgentResponse(Guid.NewGuid(), "Workshop PC", AgentLifecycleState.Active, null, 1));
            var pending = new PendingCall();
            var extensions = new AgentExtensionsTests.RecordingExtensionsClient { InstallGate = pending.WaitAsync };
            var notifications = new PrinterPageTabsTests.RecordingNotifications();
            var viewModel = new ExtensionsViewModel(extensions, new AgentDirectory(agents, agents), notifications);
            await viewModel.LoadCommand.ExecuteAsync(null);
            var closed = InDialog(viewModel);

            var install = viewModel.InstallCommand.ExecuteAsync(_ => Task.FromResult<Stream>(new MemoryStream([1, 2, 3])));
            await pending.Started;
            viewModel.CloseCommand.Execute(null);
            await install;

            Assert.True(closed.IsCompleted);
            Assert.True(pending.Token.IsCancellationRequested);
            Assert.Null(extensions.LastPackage);
            Assert.Empty(notifications.Errors);
            Assert.False(viewModel.IsBusy);
        });
    }

    [Fact]
    public async Task Cancelling_the_printer_dialog_cancels_a_running_connection_test()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var pending = new PendingCall();
            var commands = new PrinterPageTabsTests.FakeCommands
            {
                ConnectionTest = async ct =>
                {
                    await pending.WaitAsync(ct);
                    return ConnectionTestResult.Ok();
                },
            };
            var printer = new PrinterViewModel(new Printer { Name = "My printer", ConnectorId = "acme.printer" });
            var viewModel = new EditPrinterViewModel(printer, Guid.NewGuid(), commands);
            var closed = InDialog(viewModel);

            var test = viewModel.TestConnectionCommand.ExecuteAsync(null);
            await pending.Started;
            viewModel.CancelCommand.Execute(null);
            await test;

            Assert.Null(await closed);
            Assert.True(pending.Token.IsCancellationRequested);
            Assert.False(viewModel.IsTesting);
            Assert.False(viewModel.HasTestResult);
        });
    }
}
