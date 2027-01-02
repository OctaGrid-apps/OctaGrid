using OctaGrid.Client.Contracts;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

[Collection(UiCollection.Name)]
public class DashboardFilterTests
{
    internal sealed class FakePrintersClient : IPrintersClient
    {
        private readonly List<PrinterResponse> _printers;

        public FakePrintersClient(params (string Name, string ConnectorId)[] printers) =>
            _printers = printers
                .Select(p => new PrinterResponse(Guid.NewGuid(), p.Name, p.ConnectorId, new Dictionary<string, string>(), [], true, 1))
                .ToList();

        /// <summary>What the next load returns; tests change it to simulate printers edited elsewhere.</summary>
        public List<PrinterResponse> Printers => _printers;

        /// <summary>How many times the printers were listed.</summary>
        public int Lists { get; private set; }

        public Exception? ListFails { get; set; }

        /// <summary>Holds the next list back after it was read, so a later one can be answered first.</summary>
        public Task? HoldNextList { get; set; }

        public async Task<IReadOnlyList<PrinterResponse>> GetPrintersListAsync(Guid workspaceId, GetPrintersQuery query, CancellationToken cancellationToken)
        {
            Lists++;
            if (ListFails is { } failure)
            {
                throw failure;
            }

            // Like the backend: a list does not say which secrets are saved.
            var printers = _printers.Select(p => p with { SecretKeys = null }).ToList();
            var hold = HoldNextList;
            HoldNextList = null;
            if (hold is not null)
            {
                await hold;
            }

            return printers;
        }

        public Task<PrinterResponse> CreatePrinterAsync(Guid workspaceId, CreatePrinterRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeletePrinterAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ExportPrinterProfilesAsync(Guid workspaceId, ExportPrinterProfilesRequest request, Stream destination, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PrinterResponse>> ImportPrinterProfilesAsync(Guid workspaceId, ImportPrinterProfilesRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterProfilesFile> ReadPrinterProfilesAsync(Guid workspaceId, Stream content, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <summary>The workspace the last single printer was read from.</summary>
        public Guid? LastReadWorkspace { get; private set; }

        public Task<PrinterResponse> GetPrinterAsync(Guid workspaceId, Guid printerId, CancellationToken cancellationToken)
        {
            LastReadWorkspace = workspaceId;
            return _printers.FirstOrDefault(p => p.Id == printerId) is { } printer
                ? Task.FromResult(printer)
                : throw new NotFoundException("Printer", printerId);
        }

        public Task SetPrinterEnabledAsync(Guid printerId, bool state, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterResponse> UpdateIdentityAsync(Guid printerId, UpdatePrinterIdentityRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <summary>Saves an edit; without it no edit is expected.</summary>
        public Func<UpdatePrinterRequest, CancellationToken, Task>? OnUpdate { get; set; }

        public async Task<PrinterResponse> UpdatePrinterAsync(Guid printerId, UpdatePrinterRequest request, CancellationToken cancellationToken)
        {
            await (OnUpdate ?? throw new NotSupportedException())(request, cancellationToken);
            return _printers.Single(p => p.Id == printerId);
        }
    }

    private static async Task<DashboardsViewModel> Page(InMemorySettingsStore settings, bool reportOffline = true)
    {
        var state = new ApplicationState(settings)
        {
            SelectedWorkspace = new Workspace { Id = DesignOctaGridClient.DefaultWorkspaceId, Name = "Default" },
        };
        var viewModel = new DashboardsViewModel(
            new DesignOctaGridClient(),
            new FakePrintersClient(("A", "bambu"), ("B", "bambu"), ("C", "moonraker")),
            state,
            new DesignPrinterCommandsClient(),
            new ByteArrayImageCache(),
            settings);
        await viewModel.LoadDataCommand.ExecuteAsync(null);
        if (reportOffline)
        {
            foreach (var card in viewModel.Printers.ToList())
            {
                card.Item.State = UniversalPrinterState.Offline;
            }
        }

        return viewModel;
    }

    private static int Count(DashboardsViewModel vm, UniversalPrinterState state) =>
        vm.StatusFilters.Single(f => f.State == state).Count;

    [Fact]
    public async Task Badges_count_printers_per_status_and_clicking_one_filters_the_list()
    {
        var vm = await Page(new InMemorySettingsStore());
        vm.Printers[0].Item.State = UniversalPrinterState.Idle;
        vm.Printers[1].Item.State = UniversalPrinterState.Printing;

        Assert.Equal(1, Count(vm, UniversalPrinterState.Idle));
        Assert.Equal(1, Count(vm, UniversalPrinterState.Printing));
        Assert.Equal(1, Count(vm, UniversalPrinterState.Offline));
        Assert.Equal(0, Count(vm, UniversalPrinterState.Paused));

        vm.StatusFilters.Single(f => f.State == UniversalPrinterState.Printing).IsSelected = true;

        Assert.Equal(["B"], vm.Printers.Select(p => p.Item.Name));
        Assert.False(vm.IsFilterHidingAll);
    }

    [Fact]
    public async Task Badges_for_states_without_printers_are_hidden_unless_selected()
    {
        var vm = await Page(new InMemorySettingsStore());
        var offline = vm.StatusFilters.Single(f => f.State == UniversalPrinterState.Offline);
        var paused = vm.StatusFilters.Single(f => f.State == UniversalPrinterState.Paused);

        Assert.True(offline.IsVisible);
        Assert.False(paused.IsVisible);

        paused.IsSelected = true;
        Assert.True(paused.IsVisible);

        paused.IsSelected = false;
        Assert.False(paused.IsVisible);
    }

    [Fact]
    public async Task Only_reported_states_get_a_badge_while_the_other_printers_are_connecting()
    {
        var vm = await Page(new InMemorySettingsStore(), reportOffline: false);
        // The design-time agent has no connectors, so mark them available: only those printers are expected to report.
        foreach (var card in vm.Printers)
        {
            card.Item.IsConnectorAvailable = true;
        }

        Assert.Equal([UniversalPrinterState.Connecting], VisibleBadges(vm));
        Assert.Equal(3, Count(vm, UniversalPrinterState.Connecting));

        vm.Printers[0].Item.State = UniversalPrinterState.Idle;
        vm.Printers[1].Item.State = UniversalPrinterState.Idle;
        Assert.Equal([UniversalPrinterState.Connecting, UniversalPrinterState.Idle], VisibleBadges(vm));
        Assert.Equal(1, Count(vm, UniversalPrinterState.Connecting));

        vm.Printers[2].Item.State = UniversalPrinterState.Printing;
        Assert.Equal([UniversalPrinterState.Idle, UniversalPrinterState.Printing], VisibleBadges(vm));
    }

    [Fact]
    public async Task A_printer_the_agent_reports_as_connecting_counts_as_connecting()
    {
        var vm = await Page(new InMemorySettingsStore());

        vm.Printers[0].Item.State = UniversalPrinterState.Connecting;

        Assert.Equal(1, Count(vm, UniversalPrinterState.Connecting));
        Assert.Equal(2, Count(vm, UniversalPrinterState.Offline));
    }

    [Fact]
    public async Task Printers_without_a_loaded_connector_are_not_counted_as_connecting()
    {
        var vm = await Page(new InMemorySettingsStore(), reportOffline: false);

        Assert.Empty(VisibleBadges(vm));
    }

    [Fact]
    public void A_printer_that_has_not_reported_shows_connecting_not_offline()
    {
        var widget = new PrinterStatusWidget();

        Assert.Equal(UniversalPrinterState.Connecting, widget.DisplayState);

        widget.State = UniversalPrinterState.Offline;
        Assert.Equal(UniversalPrinterState.Offline, widget.DisplayState);
    }

    private static List<UniversalPrinterState> VisibleBadges(DashboardsViewModel vm) =>
        vm.StatusFilters.Where(f => f.IsVisible).Select(f => f.State).ToList();

    [Fact]
    public void The_start_pause_label_follows_the_printer_state()
    {
        var widget = new PrinterStatusWidget { State = UniversalPrinterState.Idle };
        var changed = new List<string?>();
        widget.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        widget.State = UniversalPrinterState.Printing;

        Assert.Contains(nameof(PrinterStatusWidget.StartPauseLabel), changed);
        Assert.Equal("Pause", widget.StartPauseLabel);
    }

    [Fact]
    public async Task Selecting_another_badge_replaces_the_filter_and_selecting_it_again_clears_it()
    {
        var vm = await Page(new InMemorySettingsStore());
        var idle = vm.StatusFilters.Single(f => f.State == UniversalPrinterState.Idle);
        var offline = vm.StatusFilters.Single(f => f.State == UniversalPrinterState.Offline);

        idle.IsSelected = true;
        Assert.True(vm.IsFilterHidingAll);
        offline.IsSelected = true;

        Assert.False(idle.IsSelected);
        Assert.Equal(3, vm.Printers.Count);

        offline.IsSelected = false;
        Assert.Equal(3, vm.Printers.Count);
    }

    [Fact]
    public async Task A_printer_changing_state_moves_between_badges_and_leaves_the_filtered_list()
    {
        var vm = await Page(new InMemorySettingsStore());
        vm.StatusFilters.Single(f => f.State == UniversalPrinterState.Offline).IsSelected = true;
        var first = vm.Printers[0];

        first.Item.State = UniversalPrinterState.Idle;

        Assert.DoesNotContain(first, vm.Printers);
        Assert.Equal(2, Count(vm, UniversalPrinterState.Offline));
        Assert.Equal(1, Count(vm, UniversalPrinterState.Idle));
    }

    [Fact]
    public async Task The_connector_dropdown_filters_printers_and_narrows_the_badge_counts()
    {
        var vm = await Page(new InMemorySettingsStore());

        Assert.Equal(["All printers", "bambu", "moonraker"], vm.ConnectorOptions.Select(o => o.DisplayName));

        vm.SelectedConnector = vm.ConnectorOptions.Single(o => o.ConnectorId == "moonraker");

        Assert.Equal(["C"], vm.Printers.Select(p => p.Item.Name));
        Assert.Equal(1, Count(vm, UniversalPrinterState.Offline));
    }

    [Fact]
    public async Task The_selected_filters_are_saved_and_applied_after_a_restart()
    {
        var settings = new InMemorySettingsStore();
        var vm = await Page(settings);
        vm.StatusFilters.Single(f => f.State == UniversalPrinterState.Offline).IsSelected = true;
        vm.SelectedConnector = vm.ConnectorOptions.Single(o => o.ConnectorId == "bambu");

        Assert.Equal(UniversalPrinterState.Offline, settings.ClientSettings.DashboardStatusFilter);
        Assert.Equal("bambu", settings.ClientSettings.DashboardConnectorFilter);

        var restarted = await Page(new InMemorySettingsStore(settings.ClientSettings));

        Assert.Equal("bambu", restarted.SelectedConnector.ConnectorId);
        Assert.True(restarted.StatusFilters.Single(f => f.State == UniversalPrinterState.Offline).IsSelected);
        Assert.Equal(["A", "B"], restarted.Printers.Select(p => p.Item.Name));
    }

    [Fact]
    public async Task A_saved_status_filter_does_not_hide_printers_that_have_not_reported_yet()
    {
        var settings = new InMemorySettingsStore(new ClientSettings { DashboardStatusFilter = UniversalPrinterState.Printing });

        var vm = await Page(settings, reportOffline: false);

        Assert.Equal(3, vm.Printers.Count);
        Assert.False(vm.IsFilterHidingAll);
        Assert.Equal(0, Count(vm, UniversalPrinterState.Offline));

        vm.Printers[0].Item.State = UniversalPrinterState.Idle;

        Assert.Equal(2, vm.Printers.Count);
    }

    [Fact]
    public async Task A_saved_connector_without_printers_falls_back_to_all_printers()
    {
        var settings = new InMemorySettingsStore(new ClientSettings { DashboardConnectorFilter = "gone" });

        var vm = await Page(settings);

        Assert.Null(vm.SelectedConnector.ConnectorId);
        Assert.Equal(3, vm.Printers.Count);
        Assert.Equal("gone", settings.ClientSettings.DashboardConnectorFilter);
    }
}
