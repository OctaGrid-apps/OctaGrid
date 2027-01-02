using System.Threading.Channels;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

/// <summary>Each agent has its own connectors; the catalog keeps them per agent and names them for the views.</summary>
[Collection(UiCollection.Name)]
public sealed class ConnectorCatalogTests
{
    private static readonly ConnectorDescriptor Bambu = Connector("octagrid.bambu-mqtt", "Bambu Lab");
    private static readonly ConnectorDescriptor Moonraker = Connector("octagrid.moonraker", "Moonraker");

    private static ConnectorDescriptor Connector(string id, string name) =>
        new(id, name, "1.0.0", "OctaGrid", ConnectorCapabilities.None, []);

    private static ConnectorCatalog NewCatalog(IPrinterCommandsClient? commands = null, TimeProvider? time = null)
    {
        var design = new DesignOctaGridClient();
        return new ConnectorCatalog(commands ?? new DesignPrinterCommandsClient(), design, time: time);
    }

    [Fact]
    public async Task Loading_tries_again_with_a_growing_delay_until_every_agent_was_read()
    {
        var commands = new ConnectorsByAgent();
        var timers = new ManualTimers();
        var catalog = NewCatalog(commands, timers);
        var cancellationToken = TestContext.Current.CancellationToken;

        var loading = catalog.LoadAsync(cancellationToken);
        var first = await timers.NextAsync(cancellationToken);
        first.Fire();
        var second = await timers.NextAsync(cancellationToken);
        commands.Connectors[DesignOctaGridClient.DesignAgentId] = [Bambu];
        second.Fire();
        await loading;

        Assert.Equal(ConnectorCatalog.FirstRetryDelay, first.DueTime);
        Assert.Equal(ConnectorCatalog.FirstRetryDelay * 2, second.DueTime);
        Assert.Equal([Bambu], catalog.ForAgent(DesignOctaGridClient.DesignAgentId));
    }

    [Fact]
    public void The_connectors_of_each_agent_are_kept_apart_and_listed_once()
    {
        var catalog = NewCatalog();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        catalog.Set(first, [Bambu]);
        catalog.Set(second, [Bambu, Moonraker]);

        Assert.Equal([Bambu], catalog.ForAgent(first));
        Assert.Equal([Bambu, Moonraker], catalog.ForAgent(second));
        Assert.Equal(["octagrid.bambu-mqtt", "octagrid.moonraker"], catalog.Connectors.Select(c => c.Id).Order());
        Assert.Equal("Moonraker", catalog.Find(second, "OCTAGRID.MOONRAKER")?.DisplayName);
        Assert.Null(catalog.Find(first, "octagrid.moonraker"));
        Assert.Null(catalog.Find(null, "octagrid.bambu-mqtt"));
    }

    [Fact]
    public async Task Reading_an_agent_again_replaces_its_connectors()
    {
        var commands = new ConnectorsByAgent();
        var catalog = NewCatalog(commands);
        var agentId = Guid.NewGuid();
        catalog.Set(agentId, [Bambu]);

        commands.Connectors[agentId] = [Moonraker];
        await catalog.RefreshAsync(agentId, CancellationToken.None);

        Assert.Equal([Moonraker], catalog.ForAgent(agentId));
    }

    [Fact]
    public async Task An_agent_that_cannot_be_reached_fails_the_refresh_of_that_agent()
    {
        var catalog = NewCatalog(new ConnectorsByAgent());

        await Assert.ThrowsAsync<AgentUnavailableException>(() => catalog.RefreshAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task An_agent_that_is_not_known_keeps_what_was_read_and_one_that_is_gone_is_dropped()
    {
        var commands = new ConnectorsByAgent();
        var catalog = NewCatalog(commands);
        var gone = Guid.NewGuid();
        catalog.Set(DesignOctaGridClient.DesignAgentId, [Bambu]);
        catalog.Set(gone, [Moonraker]);

        Assert.False(await catalog.RefreshAsync(TestContext.Current.CancellationToken));

        Assert.Equal([Bambu], catalog.ForAgent(DesignOctaGridClient.DesignAgentId));
        Assert.Empty(catalog.ForAgent(gone));
    }

    [Fact]
    public async Task A_workspace_that_cannot_be_read_drops_nothing()
    {
        var commands = new ConnectorsByAgent { Fails = true };
        var catalog = NewCatalog(commands);
        catalog.Set(DesignOctaGridClient.DesignAgentId, [Bambu]);

        Assert.False(await catalog.RefreshAsync(TestContext.Current.CancellationToken));

        Assert.Equal([Bambu], catalog.ForAgent(DesignOctaGridClient.DesignAgentId));
    }

    [Fact]
    public async Task A_read_that_began_before_a_change_does_not_undo_it()
    {
        var agentId = DesignOctaGridClient.DesignAgentId;
        var held = new TaskCompletionSource();
        var commands = new ConnectorsByAgent { Connectors = { [agentId] = [Bambu] }, WorkspaceAnswersAfter = held.Task };
        var catalog = NewCatalog(commands);

        var loading = catalog.RefreshAsync(TestContext.Current.CancellationToken);
        commands.Connectors[agentId] = [Moonraker];
        await catalog.RefreshAsync(agentId, TestContext.Current.CancellationToken);
        held.SetResult();
        await loading;

        Assert.Equal([Moonraker], catalog.ForAgent(agentId));
    }

    [Fact]
    public async Task An_agent_read_during_an_older_full_read_is_not_dropped_by_it()
    {
        var added = Guid.NewGuid();
        var held = new TaskCompletionSource();
        var commands = new ConnectorsByAgent { Connectors = { [DesignOctaGridClient.DesignAgentId] = [Bambu] }, WorkspaceAnswersAfter = held.Task };
        var catalog = NewCatalog(commands);

        var loading = catalog.RefreshAsync(TestContext.Current.CancellationToken);
        commands.Connectors[added] = [Moonraker];
        await catalog.RefreshAsync(added, TestContext.Current.CancellationToken);
        held.SetResult();
        await loading;

        Assert.Equal([Moonraker], catalog.ForAgent(added));
    }

    [Fact]
    public async Task A_change_of_an_agent_that_went_offline_meanwhile_is_still_read()
    {
        var agentId = Guid.NewGuid();
        var catalog = NewCatalog(new ConnectorsByAgent { Connectors = { [agentId] = [Moonraker] }, Offline = true });

        await HeadlessUi.SendAsync(new AgentConnectorsChangedMessage(agentId));

        Assert.Equal([Moonraker], catalog.ForAgent(agentId));
    }

    /// <summary>Timers that fire only when a test fires them.</summary>
    private sealed class ManualTimers : TimeProvider
    {
        private readonly Channel<ManualTimer> _created = Channel.CreateUnbounded<ManualTimer>();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(callback, state, dueTime);
            _created.Writer.TryWrite(timer);
            return timer;
        }

        /// <summary>Waits for the next timer to be created.</summary>
        public ValueTask<ManualTimer> NextAsync(CancellationToken cancellationToken) => _created.Reader.ReadAsync(cancellationToken);
    }

    private sealed class ManualTimer : ITimer
    {
        private readonly TimerCallback _callback;
        private readonly object? _state;

        public ManualTimer(TimerCallback callback, object? state, TimeSpan dueTime)
        {
            _callback = callback;
            _state = state;
            DueTime = dueTime;
        }

        public TimeSpan DueTime { get; }

        public void Fire() => _callback(_state);

        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ConnectorsByAgent : IPrinterCommandsClient
    {
        public Dictionary<Guid, IReadOnlyList<ConnectorDescriptor>> Connectors { get; } = [];

        public Task<IReadOnlyList<ConnectorDescriptor>> GetConnectorsAsync(Guid agentId, CancellationToken cancellationToken) =>
            !Offline && Connectors.TryGetValue(agentId, out var connectors)
                ? Task.FromResult(connectors)
                : throw new AgentUnavailableException(agentId, "The agent is not connected.");

        /// <summary>Whether the agents are offline: only the list of a workspace still describes them.</summary>
        public bool Offline { get; init; }

        /// <summary>Whether reading a workspace fails.</summary>
        public bool Fails { get; init; }

        /// <summary>Holds back the answer for a workspace, which is made when it is asked for.</summary>
        public Task WorkspaceAnswersAfter { get; init; } = Task.CompletedTask;

        public async Task<IReadOnlyList<AgentConnectorsResponse>> GetWorkspaceConnectorsAsync(Guid workspaceId, CancellationToken cancellationToken)
        {
            if (Fails)
            {
                throw new HttpRequestException("The backend cannot be reached.");
            }

            var answer = Connectors.Keys.Append(DesignOctaGridClient.DesignAgentId).Distinct()
                .Select(id => new AgentConnectorsResponse(id, Connectors.GetValueOrDefault(id)))
                .ToList();
            await WorkspaceAnswersAfter.WaitAsync(cancellationToken);
            return answer;
        }

        public Task DeleteFileAsync(Guid printerId, string fileName, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Stream> OpenFileAsync(Guid printerId, string fileName, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterCamera?> GetCameraAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public IAsyncEnumerable<byte[]> WatchCameraAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ConsolePage> GetPrinterConsoleAsync(Guid printerId, long? afterSequence, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterEventPage> GetPrinterEventsAsync(Guid printerId, long? afterSequence, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PrintMetadata>> GetPrinterFilesAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PrintMetadata>> GetPrinterFileDetailsAsync(Guid printerId, IReadOnlyList<string> fileNames, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrintThumbnail?> GetThumbnailAsync(Guid printerId, string fileName, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task HomePrinterAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task MovePrinterAsync(Guid printerId, MotionAxis axis, double distanceMm, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetTemperatureAsync(Guid printerId, string sensorId, int celsius, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ExtrudeFilamentAsync(Guid printerId, string sensorId, int distanceMm, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task EditFilamentAsync(Guid printerId, FilamentEdit edit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task PausePrintJobAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task TrustPrinterIdentityAsync(Guid printerId, string identity, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ResumePrintJobAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SendConsoleCommandAsync(Guid printerId, string command, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OfferedPrinterActions> GetPrinterActionsAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterActionPreferences> GetPrinterActionPreferencesAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RunPrinterActionAsync(Guid printerId, PrinterActionRun run, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<UserPrinterAction>> GetUserPrinterActionsAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<UserPrinterAction> SaveUserPrinterActionAsync(Guid printerId, UserPrinterAction action, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeleteUserPrinterActionAsync(Guid printerId, Guid actionId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetPrinterActionHiddenAsync(Guid printerId, string actionId, bool hidden, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetPinnedPrinterActionsAsync(Guid printerId, PrinterActionPins pins, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SavePrinterActionOverrideAsync(Guid printerId, PrinterActionOverride change, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ResetPrinterActionOverrideAsync(Guid printerId, string actionId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetPrinterActionOrderAsync(Guid printerId, IReadOnlyList<string> actionIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<MissingPrinterActions> GetMissingPrinterActionsAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ClearMissingPrinterActionsAsync(Guid printerId, IReadOnlyList<string> actionIds, long printerVersion, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrintStartPlan?> GetPrintStartPlanAsync(Guid printerId, string fileName, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task StartPrintJobAsync(Guid printerId, string fileName, PrintStartChoices? choices, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task StopPrintJobAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ConnectionTestResult> TestConnectionAsync(
            Guid workspaceId,
            string connectorId,
            IReadOnlyDictionary<string, string> settings,
            Guid? printerId,
            Guid? agentId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<DiscoveredPrinter>> DiscoverPrintersAsync(Guid workspaceId, Guid? agentId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task UploadFileAsync(Guid printerId, Stream stream, string fileName, bool overwrite, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
