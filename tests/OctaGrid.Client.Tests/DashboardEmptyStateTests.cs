using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Controls;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

/// <summary>A dashboard with nothing to show says why and points to the Printers page, but only once it knows.</summary>
[Collection(UiCollection.Name)]
public class DashboardEmptyStateTests
{
    private sealed class PrintersClient : IPrintersClient
    {
        /// <summary>What the next load returns: the printers of the workspace, with whether each is enabled.</summary>
        public List<(string Name, bool Enabled)> Printers { get; } = [];

        public Exception? Failure { get; set; }

        public Task<IReadOnlyList<PrinterResponse>> GetPrintersListAsync(Guid workspaceId, GetPrintersQuery query, CancellationToken cancellationToken)
        {
            if (Failure is not null)
            {
                return Task.FromException<IReadOnlyList<PrinterResponse>>(Failure);
            }

            return Task.FromResult<IReadOnlyList<PrinterResponse>>(Printers
                .Where(p => query.Enabled is null || p.Enabled == query.Enabled)
                .Select(p => new PrinterResponse(Guid.NewGuid(), p.Name, "acme.printer", new Dictionary<string, string>(), [], p.Enabled, 1))
                .ToList());
        }

        public Task<PrinterResponse> CreatePrinterAsync(Guid workspaceId, CreatePrinterRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeletePrinterAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ExportPrinterProfilesAsync(Guid workspaceId, ExportPrinterProfilesRequest request, Stream destination, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PrinterResponse>> ImportPrinterProfilesAsync(Guid workspaceId, ImportPrinterProfilesRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterProfilesFile> ReadPrinterProfilesAsync(Guid workspaceId, Stream content, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterResponse> GetPrinterAsync(Guid workspaceId, Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetPrinterEnabledAsync(Guid printerId, bool state, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterResponse> UpdateIdentityAsync(Guid printerId, UpdatePrinterIdentityRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterResponse> UpdatePrinterAsync(Guid printerId, UpdatePrinterRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static DashboardsViewModel Page(PrintersClient printers, WorkspacePermissions? permissions = null)
    {
        var settings = new InMemorySettingsStore();
        var state = new ApplicationState(settings)
        {
            SelectedWorkspace = new Workspace { Id = DesignOctaGridClient.DefaultWorkspaceId, Name = "Default" },
        };
        return new DashboardsViewModel(
            new DesignOctaGridClient(),
            printers,
            state,
            new DesignPrinterCommandsClient(),
            new ByteArrayImageCache(),
            settings,
            permissions: permissions);
    }

    private static WorkspacePermissions As(params Permission[] granted)
    {
        var state = new ApplicationState(new InMemorySettingsStore())
        {
            SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab", Permissions = granted },
        };
        return new WorkspacePermissions(state);
    }

    [Fact]
    public async Task The_empty_state_shows_only_after_a_load_found_no_printers_and_goes_once_one_is_added()
    {
        var printers = new PrintersClient();
        var vm = Page(printers);

        Assert.False(vm.HasNoPrinters);

        await vm.LoadDataCommand.ExecuteAsync(null);
        Assert.True(vm.HasNoPrinters);
        Assert.False(vm.HasOnlyDisabledPrinters);

        printers.Printers.Add(("Voron", true));
        await vm.LoadDataCommand.ExecuteAsync(null);
        Assert.False(vm.HasNoPrinters);
        Assert.False(vm.HasOnlyDisabledPrinters);
    }

    [Fact]
    public async Task Printers_that_are_all_disabled_get_their_own_message_instead_of_no_printers()
    {
        var printers = new PrintersClient();
        printers.Printers.Add(("Voron", false));
        var vm = Page(printers);

        await vm.LoadDataCommand.ExecuteAsync(null);

        Assert.False(vm.HasNoPrinters);
        Assert.True(vm.HasOnlyDisabledPrinters);
    }

    [Fact]
    public async Task A_failed_load_does_not_claim_there_are_no_printers()
    {
        var printers = new PrintersClient { Failure = new AgentUnavailableException(Guid.NewGuid(), "The agent is not connected.") };
        var vm = Page(printers);

        await Assert.ThrowsAnyAsync<Exception>(() => vm.LoadDataCommand.ExecuteAsync(null));

        Assert.False(vm.HasNoPrinters);
        Assert.False(vm.HasOnlyDisabledPrinters);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_message_shows_for_everyone_and_the_button_only_for_those_who_may_add_printers(bool mayManagePrinters)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var permissions = mayManagePrinters ? As(Permission.View, Permission.ManagePrinters) : As(Permission.View);
            var vm = Page(new PrintersClient(), permissions);
            await vm.LoadDataCommand.ExecuteAsync(null);

            var window = new Window { Content = new DashboardsView { DataContext = vm }, Width = 1000, Height = 700 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var emptyState = window.GetVisualDescendants().OfType<EmptyState>().Single(e => e.IsEffectivelyVisible);
            Assert.Equal("No printers yet", emptyState.Title);
            var peer = ControlAutomationPeer.CreatePeerForElement(emptyState);
            Assert.Equal("No printers yet", peer.GetName());
            Assert.Equal(emptyState.Message, peer.GetHelpText());
            var button = emptyState.GetVisualDescendants().OfType<Button>().Single();
            Assert.Equal(mayManagePrinters, button.IsEffectivelyVisible);

            window.Close();
        });
    }

    [Fact]
    public async Task The_button_opens_the_printers_page()
    {
        await HeadlessUi.Run(() =>
        {
            var main = DesignData.Main;
            var window = new Window { Content = new MainView { DataContext = main }, Width = 1000, Height = 700 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var rail = window.GetVisualDescendants().OfType<NavigationRail>().Single();
            Assert.IsType<DashboardsView>(rail.CurrentPage);

            main.DashboardsPage.OpenPrintersPageCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            Assert.IsType<PrinterListView>(rail.CurrentPage);
            Assert.Same(main.PrintersPage, rail.CurrentPage!.DataContext);

            window.Close();
        });
    }
}
