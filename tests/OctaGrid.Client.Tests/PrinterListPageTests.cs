using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Controls;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

/// <summary>The Printers page: its empty state, its count and the row whose printer is being switched on or off.</summary>
[Collection(UiCollection.Name)]
public class PrinterListPageTests
{
    private readonly PrintersClient _client = new();

    [Fact]
    public async Task The_page_claims_no_printers_only_after_a_load_found_none()
    {
        _client.Failure = new AgentUnavailableException(Guid.NewGuid(), "The agent is not connected.");
        var vm = Page();
        await Assert.ThrowsAnyAsync<Exception>(() => vm.LoadDataCommand.ExecuteAsync(null));
        Assert.False(vm.HasNoPrinters);

        _client.Failure = null;
        await vm.LoadDataCommand.ExecuteAsync(null);
        Assert.True(vm.HasNoPrinters);
    }

    [Fact]
    public async Task The_count_and_the_empty_state_follow_printers_being_added_and_deleted()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);

            var first = _client.Add("Voron");
            Upserted(first);
            Assert.False(vm.HasNoPrinters);
            Assert.Equal("1 printer", vm.PrinterCountText);

            var second = _client.Add("Prusa");
            Upserted(second);
            Assert.Equal("2 printers", vm.PrinterCountText);

            Deleted(first);
            Deleted(second);
            Assert.True(vm.HasNoPrinters);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_empty_state_offers_create_and_import_only_to_those_who_may_add_printers(bool mayManagePrinters)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var vm = Page(mayManagePrinters ? As(Permission.View, Permission.ManagePrinters) : As(Permission.View));
            await vm.LoadDataCommand.ExecuteAsync(null);
            var window = Show(vm);

            var emptyState = window.GetVisualDescendants().OfType<EmptyState>().Single(e => e.IsEffectivelyVisible);
            Assert.Equal("No printers yet", emptyState.Title);
            var buttons = emptyState.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.GetVisualDescendants().OfType<TextBlock>().Single().Text);
            Assert.Equal(mayManagePrinters ? ["Create new printer", "Import printers"] : [], buttons);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "Connect a printer");

            window.Close();
        });
    }

    [Fact]
    public async Task Switching_a_printer_locks_only_its_row_until_it_is_saved()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var first = _client.Add("Voron");
            var second = _client.Add("Prusa");
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            var window = Show(vm);

            Click(Toggle(window, first));
            Assert.False(Toggle(window, first).IsEffectivelyEnabled);
            Assert.True(Busy(window, first).IsEffectivelyVisible);
            Assert.True(Toggle(window, second).IsEffectivelyEnabled);
            Assert.False(Busy(window, second).IsEffectivelyVisible);

            // The second printer is switched while the first is still being saved: both saves must reach the backend.
            Click(Toggle(window, second));
            Assert.Equal([first, second], _client.Saves.Select(s => s.PrinterId));
            Assert.All(_client.Saves, s => Assert.True(s.Enabled));
            Assert.All(_client.Saves, s => Assert.False(s.CancellationToken.IsCancellationRequested));

            _client.Saves[0].Done.SetResult();
            Dispatcher.UIThread.RunJobs();
            Assert.True(Toggle(window, first).IsEffectivelyEnabled);
            Assert.False(Toggle(window, second).IsEffectivelyEnabled);

            _client.Saves[1].Done.SetResult();
            await vm.ChangePrinterEnabledCommand.ExecutionTask!;
            Dispatcher.UIThread.RunJobs();
            Assert.True(Toggle(window, second).IsEffectivelyEnabled);

            window.Close();
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_row_replaced_while_its_switch_is_saved_stays_locked_until_then(bool reload)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("Voron");
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            var switched = vm.Printers.OfType<PrinterListItem>().Single();
            var switching = vm.ChangePrinterEnabledCommand.ExecuteAsync(switched);

            if (reload)
            {
                await vm.LoadDataCommand.ExecuteAsync(null);
            }
            else
            {
                Upserted(printer, version: 2);
            }

            var replacement = vm.Printers.OfType<PrinterListItem>().Single();
            Assert.NotSame(switched, replacement);
            Assert.True(replacement.IsChangingEnabled);

            _client.Saves[0].Done.SetResult();
            await switching;
            Assert.False(replacement.IsChangingEnabled);
        });
    }

    [Fact]
    public async Task A_row_is_unlocked_when_saving_fails()
    {
        _client.Add("Voron");
        var vm = Page();
        await vm.LoadDataCommand.ExecuteAsync(null);
        var item = vm.Printers.OfType<PrinterListItem>().Single();

        var switching = vm.ChangePrinterEnabledCommand.ExecuteAsync(item);
        Assert.True(item.IsChangingEnabled);
        _client.Saves[0].Done.SetException(new NotFoundException("The printer is gone."));

        await Assert.ThrowsAsync<NotFoundException>(() => switching);
        Assert.False(item.IsChangingEnabled);
    }

    private PrinterListViewModel Page(WorkspacePermissions? permissions = null) => new(
        _client,
        new PrinterPageTabsTests.RecordingNotifications(),
        new ApplicationState(new InMemorySettingsStore()) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab" } },
        new DesignPrinterCommandsClient(),
        permissions: permissions);

    private static WorkspacePermissions As(params Permission[] granted) =>
        new(new ApplicationState(new InMemorySettingsStore())
        {
            SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab", Permissions = granted },
        });

    private static Window Show(PrinterListViewModel vm)
    {
        var window = new Window { Content = new PrinterListView { DataContext = vm }, Width = 1000, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static ToggleSwitch Toggle(Window window, Guid printerId) => InRow<ToggleSwitch>(window, printerId);

    private static ProgressBar Busy(Window window, Guid printerId) => InRow<ProgressBar>(window, printerId);

    private static T InRow<T>(Window window, Guid printerId)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.DataContext is PrinterListItem item && item.Id == printerId);

    private static void Click(ToggleSwitch toggle)
    {
        toggle.IsChecked = !toggle.IsChecked;
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Upserted(Guid printerId, long version = 1) =>
        WeakReferenceMessenger.Default.Send(new PrinterEntityUpsert(new EntityChanged(EntityTypes.Printer, printerId, version, ChangeKind.Upserted, Guid.NewGuid())));

    private static void Deleted(Guid printerId) =>
        WeakReferenceMessenger.Default.Send(new PrinterEntityDelete(new EntityChanged(EntityTypes.Printer, printerId, 1, ChangeKind.Deleted, Guid.NewGuid())));

    private sealed record Save(Guid PrinterId, bool Enabled, CancellationToken CancellationToken)
    {
        public TaskCompletionSource Done { get; } = new();
    }

    private sealed class PrintersClient : IPrintersClient
    {
        private readonly List<PrinterResponse> _printers = [];

        public Exception? Failure { get; set; }

        /// <summary>The switches asked for; each waits until the test completes it.</summary>
        public List<Save> Saves { get; } = [];

        public Guid Add(string name)
        {
            var id = Guid.NewGuid();
            _printers.Add(new PrinterResponse(id, name, "acme.printer", new Dictionary<string, string>(), [], false, 1));
            return id;
        }

        public Task<IReadOnlyList<PrinterResponse>> GetPrintersListAsync(Guid workspaceId, GetPrintersQuery query, CancellationToken cancellationToken) =>
            Failure is { } failure
                ? Task.FromException<IReadOnlyList<PrinterResponse>>(failure)
                : Task.FromResult<IReadOnlyList<PrinterResponse>>([.. _printers]);

        public Task<PrinterResponse> GetPrinterAsync(Guid workspaceId, Guid printerId, CancellationToken cancellationToken) =>
            Task.FromResult(_printers.Single(p => p.Id == printerId));

        public Task SetPrinterEnabledAsync(Guid printerId, bool state, CancellationToken cancellationToken)
        {
            var save = new Save(printerId, state, cancellationToken);
            Saves.Add(save);
            return save.Done.Task;
        }

        public Task<PrinterResponse> CreatePrinterAsync(Guid workspaceId, CreatePrinterRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeletePrinterAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ExportPrinterProfilesAsync(Guid workspaceId, ExportPrinterProfilesRequest request, Stream destination, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PrinterResponse>> ImportPrinterProfilesAsync(Guid workspaceId, ImportPrinterProfilesRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterProfilesFile> ReadPrinterProfilesAsync(Guid workspaceId, Stream content, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterResponse> UpdateIdentityAsync(Guid printerId, UpdatePrinterIdentityRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterResponse> UpdatePrinterAsync(Guid printerId, UpdatePrinterRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
