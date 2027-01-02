using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

/// <summary>The Files and Events tabs of the printer page: what they ask the printer for, and when.</summary>
public class PrinterPageTabsTests
{
    /// <summary>Answers instantly and records what was asked, so a test can act without waiting.</summary>
    internal sealed class FakeCommands : IPrinterCommandsClient
    {
        public List<PrinterActionDescriptor> ActionList { get; } = [];

        public int ActionRequests { get; set; }

        /// <summary>Every request that reads something about the printer's actions, also without asking its agent.</summary>
        public int ActionReads { get; private set; }

        public List<PrinterActionRun> Runs { get; } = [];

        public Exception? RunFailure { get; set; }

        /// <summary>What the next answers wait for, so that a test can do something meanwhile.</summary>
        public Task ListGate { get; set; } = Task.CompletedTask;

        public Task RunGate { get; set; } = Task.CompletedTask;

        public async Task<OfferedPrinterActions> GetPrinterActionsAsync(Guid printerId, CancellationToken cancellationToken)
        {
            ActionRequests++;
            ActionReads++;
            var answer = new OfferedPrinterActions(ActionList.ToList(), Preferences());
            await ListGate;
            return answer;
        }

        public Task<PrinterActionPreferences> GetPrinterActionPreferencesAsync(Guid printerId, CancellationToken cancellationToken)
        {
            ActionReads++;
            return Task.FromResult(Preferences());
        }

        private PrinterActionPreferences Preferences() =>
            new(
                new PrinterActionPins { PrinterVersion = PrinterVersion, Pinned = Pinned.ToList(), Unpinned = Unpinned.ToList() },
                Hidden.ToList(),
                Overrides.Values.ToList());

        public async Task RunPrinterActionAsync(Guid printerId, PrinterActionRun run, CancellationToken cancellationToken)
        {
            Runs.Add(run);
            await RunGate;
            if (RunFailure is { } failure)
            {
                throw failure;
            }
        }

        public List<UserPrinterAction> UserActions { get; } = [];

        public List<UserPrinterAction> Saved { get; } = [];

        public Exception? SaveFailure { get; set; }

        public Task<IReadOnlyList<UserPrinterAction>> GetUserPrinterActionsAsync(Guid printerId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<UserPrinterAction>>(UserActions.ToList());

        public Task<UserPrinterAction> SaveUserPrinterActionAsync(Guid printerId, UserPrinterAction action, CancellationToken cancellationToken)
        {
            if (SaveFailure is { } failure)
            {
                return Task.FromException<UserPrinterAction>(failure);
            }

            Saved.Add(action);
            return Task.FromResult(action.Id == Guid.Empty ? action with { Id = Guid.NewGuid() } : action);
        }

        public List<Guid> Deleted { get; } = [];

        public Task DeleteUserPrinterActionAsync(Guid printerId, Guid actionId, CancellationToken cancellationToken)
        {
            Deleted.Add(actionId);
            return Task.CompletedTask;
        }

        public HashSet<string> Hidden { get; } = [];

        /// <summary>The action whose hiding the backend refuses.</summary>
        public string? RefusesToHide { get; set; }

        public Task SetPrinterActionHiddenAsync(Guid printerId, string actionId, bool hidden, CancellationToken cancellationToken)
        {
            if (actionId == RefusesToHide)
            {
                return Task.FromException(new ValidationException("actionId", "The printer hides too many actions."));
            }

            if (hidden)
            {
                Hidden.Add(actionId);
            }
            else
            {
                Hidden.Remove(actionId);
            }

            return Task.CompletedTask;
        }

        public List<string> Pinned { get; } = [];

        public List<string> Unpinned { get; } = [];

        /// <summary>What happens after the pins were read and before they are saved, such as a change by someone else.</summary>
        public Action? BeforePinsSaved { get; set; }

        public Task SetPinnedPrinterActionsAsync(Guid printerId, PrinterActionPins pins, CancellationToken cancellationToken)
        {
            if (SaveFailure is { } failure)
            {
                return Task.FromException(failure);
            }

            BeforePinsSaved?.Invoke();
            if (pins.PrinterVersion != PrinterVersion)
            {
                return Task.FromException(new ConflictException());
            }

            PrinterVersion++;
            Pinned.Clear();
            Pinned.AddRange(pins.Pinned);
            Unpinned.Clear();
            Unpinned.AddRange(pins.Unpinned);
            return Task.CompletedTask;
        }

        public Dictionary<string, PrinterActionOverride> Overrides { get; } = [];

        public Task SavePrinterActionOverrideAsync(Guid printerId, PrinterActionOverride change, CancellationToken cancellationToken)
        {
            Overrides[change.ActionId] = change;
            return Task.CompletedTask;
        }

        public Task ResetPrinterActionOverrideAsync(Guid printerId, string actionId, CancellationToken cancellationToken)
        {
            Overrides.Remove(actionId);
            return Task.CompletedTask;
        }

        public List<IReadOnlyList<string>> Orders { get; } = [];

        /// <summary>When set, saving an order waits for it.</summary>
        public TaskCompletionSource? OrderGate { get; set; }

        public async Task SetPrinterActionOrderAsync(Guid printerId, IReadOnlyList<string> actionIds, CancellationToken cancellationToken)
        {
            Orders.Add(actionIds);
            if (OrderGate is { } gate)
            {
                await gate.Task;
            }
        }

        public List<MissingPrinterAction> Missing { get; } = [];

        public List<IReadOnlyList<string>> Cleared { get; } = [];

        public List<long> ClearedVersions { get; } = [];

        /// <summary>The version of the printer; pins read from another one are refused, as the backend does.</summary>
        public long PrinterVersion { get; set; }

        public Exception? ClearFailure { get; set; }

        public int MissingRequests { get; private set; }

        public Task<MissingPrinterActions> GetMissingPrinterActionsAsync(Guid printerId, CancellationToken cancellationToken)
        {
            MissingRequests++;
            return Task.FromResult(new MissingPrinterActions(PrinterVersion, Missing.ToList()));
        }

        public Task ClearMissingPrinterActionsAsync(Guid printerId, IReadOnlyList<string> actionIds, long printerVersion, CancellationToken cancellationToken)
        {
            Cleared.Add(actionIds);
            ClearedVersions.Add(printerVersion);
            if (ClearFailure is { } failure)
            {
                return Task.FromException(failure);
            }

            Missing.RemoveAll(a => actionIds.Contains(a.ActionId));
            return Task.CompletedTask;
        }

        public List<PrintMetadata> Files { get; } = [];

        public int FileRequests { get; private set; }

        public int EventRequests { get; private set; }

        public List<string> Started { get; } = [];

        public Exception? FilesFailure { get; set; }

        public List<ConnectorDescriptor> ConnectorList { get; } = [];

        /// <summary>The agent whose connectors <see cref="Catalog"/> knows; the test's printers belong to it.</summary>
        public Guid AgentId { get; } = Guid.NewGuid();

        /// <summary>A catalog that knows <see cref="ConnectorList"/> as the connectors of <see cref="AgentId"/>.</summary>
        public ConnectorCatalog Catalog()
        {
            var design = new DesignOctaGridClient();
            var catalog = new ConnectorCatalog(this, design);
            catalog.Set(AgentId, ConnectorList.ToList());
            return catalog;
        }

        public Task<IReadOnlyList<AgentConnectorsResponse>> GetWorkspaceConnectorsAsync(Guid workspaceId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ConnectorDescriptor>> GetConnectorsAsync(Guid agentId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ConnectorDescriptor>>(ConnectorList.ToList());

        /// <summary>Tasks that the next file requests await, one per request.</summary>
        public Queue<Task> FileGates { get; } = new();

        public async Task<IReadOnlyList<PrintMetadata>> GetPrinterFilesAsync(Guid printerId, CancellationToken cancellationToken)
        {
            FileRequests++;
            if (FileGates.TryDequeue(out var gate))
            {
                await gate;
            }

            return FilesFailure is { } failure ? throw failure : Files.ToList();
        }

        /// <summary>Each request for file details, with the names it asked for, in order.</summary>
        public List<IReadOnlyList<string>> DetailRequests { get; } = [];

        /// <summary>Answers requests for file details; by default each file is described as complete.</summary>
        public Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<PrintMetadata>>>? Details { get; set; }

        public Task<IReadOnlyList<PrintMetadata>> GetPrinterFileDetailsAsync(Guid printerId, IReadOnlyList<string> fileNames, CancellationToken cancellationToken)
        {
            DetailRequests.Add(fileNames);
            return Details?.Invoke(fileNames, cancellationToken) ?? Task.FromResult<IReadOnlyList<PrintMetadata>>(
                Files.Where(f => fileNames.Contains(f.FileName)).Select(f => f with { DetailsPending = false, MaterialType = "PLA" }).ToList());
        }

        public int ConsoleRequests { get; private set; }

        public Task SendConsoleCommandAsync(Guid printerId, string command, CancellationToken cancellationToken) => Task.CompletedTask;

        public PrinterCamera? Camera { get; set; }

        public int CameraRequests { get; private set; }

        public Task<PrinterCamera?> GetCameraAsync(Guid printerId, CancellationToken cancellationToken)
        {
            CameraRequests++;
            return CameraAnswer ?? (CameraFailure is { } failure ? Task.FromException<PrinterCamera?>(failure) : Task.FromResult(Camera));
        }

        /// <summary>An answer that completes later, used instead of <see cref="Camera"/>.</summary>
        public Task<PrinterCamera?>? CameraAnswer { get; set; }

        public Exception? CameraFailure { get; set; }

        /// <summary>The number of current readers of the camera.</summary>
        public int Watching { get; private set; }

        private Channel<byte[]> _pictures = Channel.CreateUnbounded<byte[]>();

        public void SendPicture(byte[] picture) => _pictures.Writer.TryWrite(picture);

        public void FailCamera(Exception exception) => _pictures.Writer.Complete(exception);

        public async IAsyncEnumerable<byte[]> WatchCameraAsync(Guid printerId, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var pictures = _pictures = Channel.CreateUnbounded<byte[]>();
            var ended = false;
            void end()
            {
                if (!ended)
                {
                    ended = true;
                    Watching--;
                }
            }

            Watching++;
            using var stopped = cancellationToken.Register(end);
            try
            {
                await foreach (var picture in pictures.Reader.ReadAllAsync(cancellationToken))
                {
                    yield return picture;
                }
            }
            finally
            {
                end();
            }
        }

        public Task<ConsolePage> GetPrinterConsoleAsync(Guid printerId, long? afterSequence, int limit, CancellationToken cancellationToken)
        {
            ConsoleRequests++;
            return Task.FromResult(new ConsolePage([], 0, false, Guid.NewGuid()));
        }

        public async Task<PrinterEventPage> GetPrinterEventsAsync(Guid printerId, long? afterSequence, int limit, CancellationToken cancellationToken)
        {
            EventRequests++;
            if (EventsFailure is not null)
            {
                throw EventsFailure;
            }

            await EventsGate;
            cancellationToken.ThrowIfCancellationRequested();
            return new PrinterEventPage([], 0, false, EventsHistoryId);
        }

        public Exception? EventsFailure { get; set; }

        /// <summary>The events are sent once this completes.</summary>
        public Task EventsGate { get; set; } = Task.CompletedTask;

        public Guid EventsHistoryId { get; } = Guid.NewGuid();

        public Exception? StartFailure { get; set; }

        /// <summary>The choices each start came with, in order.</summary>
        public List<PrintStartChoices?> StartChoices { get; } = [];

        /// <summary>What the printer offers when a file starts; null for a connector without choices.</summary>
        public PrintStartPlan? Plan { get; set; }

        public Exception? PlanFailure { get; set; }

        /// <summary>Answers plan requests in place of <see cref="Plan"/>, for a test that needs a slow read.</summary>
        public Func<CancellationToken, Task<PrintStartPlan?>>? PlanSource { get; set; }

        public Task<PrintStartPlan?> GetPrintStartPlanAsync(Guid printerId, string fileName, CancellationToken cancellationToken) =>
            PlanSource?.Invoke(cancellationToken)
            ?? (PlanFailure is { } failure ? Task.FromException<PrintStartPlan?>(failure) : Task.FromResult(Plan));

        /// <summary>What the answer to a start waits for, so that a test can do something meanwhile.</summary>
        public Task StartGate { get; set; } = Task.CompletedTask;

        public async Task StartPrintJobAsync(Guid printerId, string fileName, PrintStartChoices? choices, CancellationToken cancellationToken)
        {
            await StartGate;
            if (StartFailure is { } failure)
            {
                throw failure;
            }

            Started.Add(fileName);
            StartChoices.Add(choices);
        }

        /// <summary>Answers thumbnail requests; null means no file has a thumbnail.</summary>
        public Func<string, CancellationToken, Task<PrintThumbnail?>>? Thumbnails { get; set; }

        public Task<PrintThumbnail?> GetThumbnailAsync(Guid printerId, string fileName, CancellationToken cancellationToken) =>
            Thumbnails?.Invoke(fileName, cancellationToken) ?? Task.FromResult<PrintThumbnail?>(null);

        public Task DeleteFileAsync(Guid printerId, string fileName, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <summary>What a download of a file opens; by default the printer cannot send files.</summary>
        public Func<string, CancellationToken, Task<Stream>>? Open { get; set; }

        public Task<Stream> OpenFileAsync(Guid printerId, string fileName, CancellationToken cancellationToken) =>
            Open?.Invoke(fileName, cancellationToken) ?? throw new NotSupportedException();

        public Task HomePrinterAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task MovePrinterAsync(Guid printerId, MotionAxis axis, double distanceMm, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <summary>The targets asked for.</summary>
        public List<(string SensorId, int Celsius)> TemperaturesSet { get; } = [];

        /// <summary>What setting a temperature waits for.</summary>
        public Task TemperatureAnswer { get; set; } = Task.CompletedTask;

        public Task SetTemperatureAsync(Guid printerId, string sensorId, int celsius, CancellationToken cancellationToken)
        {
            TemperaturesSet.Add((sensorId, celsius));
            return TemperatureAnswer;
        }

        /// <summary>The filament moves asked for.</summary>
        public List<(string SensorId, int DistanceMm)> Extrusions { get; } = [];

        /// <summary>What moving filament waits for.</summary>
        public Task ExtrusionAnswer { get; set; } = Task.CompletedTask;

        public Task ExtrudeFilamentAsync(Guid printerId, string sensorId, int distanceMm, CancellationToken cancellationToken)
        {
            Extrusions.Add((sensorId, distanceMm));
            return ExtrusionAnswer;
        }

        /// <summary>The filament changes asked for.</summary>
        public List<FilamentEdit> FilamentEdits { get; } = [];

        /// <summary>What setting filament waits for.</summary>
        public Task FilamentAnswer { get; set; } = Task.CompletedTask;

        public Task EditFilamentAsync(Guid printerId, FilamentEdit edit, CancellationToken cancellationToken)
        {
            FilamentEdits.Add(edit);
            return FilamentAnswer;
        }

        public Task PausePrintJobAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <summary>The identities the user trusted, and what doing so answers.</summary>
        public List<(Guid PrinterId, string Identity)> Trusted { get; } = [];

        public Func<Task> OnTrust { get; set; } = () => Task.CompletedTask;

        public Task TrustPrinterIdentityAsync(Guid printerId, string identity, CancellationToken cancellationToken)
        {
            Trusted.Add((printerId, identity));
            return OnTrust();
        }

        public Task ResumePrintJobAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task StopPrintJobAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <summary>Answers connection tests; unset, a test is not expected.</summary>
        public Func<CancellationToken, Task<IReadOnlyList<DiscoveredPrinter>>>? Discover { get; set; }

        public Task<IReadOnlyList<DiscoveredPrinter>> DiscoverPrintersAsync(Guid workspaceId, Guid? agentId, CancellationToken cancellationToken) =>
            Discover?.Invoke(cancellationToken) ?? throw new NotSupportedException();

        public Func<CancellationToken, Task<ConnectionTestResult>>? ConnectionTest { get; set; }

        public Task<ConnectionTestResult> TestConnectionAsync(Guid workspaceId, string connectorId, IReadOnlyDictionary<string, string> settings, Guid? printerId, Guid? agentId, CancellationToken cancellationToken) =>
            ConnectionTest?.Invoke(cancellationToken) ?? throw new NotSupportedException();

        /// <summary>The name of each file uploaded, in order.</summary>
        public List<string> Uploads { get; } = [];

        /// <summary>The names an upload is refused for unless it may overwrite.</summary>
        public HashSet<string> OnPrinter { get; } = [];

        /// <summary>The content of the last upload that was not refused.</summary>
        public byte[]? Uploaded { get; private set; }

        /// <summary>What an upload does once recorded; by default it succeeds at once.</summary>
        public Func<string, CancellationToken, Task>? Upload { get; set; }

        public async Task UploadFileAsync(Guid printerId, Stream stream, string fileName, bool overwrite, CancellationToken cancellationToken)
        {
            Uploads.Add(fileName);
            if (OnPrinter.Contains(fileName) && !overwrite)
            {
                // The agent may find the file only once it has the content.
                await stream.CopyToAsync(Stream.Null, cancellationToken);
                throw FileExistsException.Named(fileName);
            }

            using var content = new MemoryStream();
            await stream.CopyToAsync(content, cancellationToken);
            Uploaded = content.ToArray();
            await (Upload?.Invoke(fileName, cancellationToken) ?? Task.CompletedTask);
        }
    }

    private const string ConnectorId = "acme.printer";

    /// <summary>Keeps the errors that were shown to the user.</summary>
    internal sealed class RecordingNotifications : INotificationService
    {
        public List<(string Title, string Message)> Errors { get; } = [];

        public void Attach(Avalonia.Controls.TopLevel topLevel)
        {
        }

        public void ShowError(string title, string message) => Errors.Add((title, message));

        public List<(string Title, string Message)> Infos { get; } = [];

        public void ShowInfo(string title, string message) => Infos.Add((title, message));

        public List<(string Title, string Message)> Successes { get; } = [];

        public void ShowSuccess(string title, string message) => Successes.Add((title, message));

        public List<(string Title, string Message)> Warnings { get; } = [];

        public void ShowWarning(string title, string message) => Warnings.Add((title, message));

        /// <summary>The messages of the work run with progress shown.</summary>
        public List<string?> Progress { get; } = [];

        public Task RunWithProgressAsync(string title, string? message, Func<IProgress<double?>, CancellationToken, Task> work, object? subject = null, CancellationToken cancellationToken = default)
        {
            Progress.Add(message);
            return work(new Progress<double?>(), cancellationToken);
        }

        public ToastContent? FindProgress(object subject) => null;
    }

    /// <summary>What the start dialog does once the user confirms: it sends the start and closes unless that was refused.</summary>
    internal static async Task<PrintStartChoices?> ConfirmAsync(PrintStartViewModel start, PrintStartChoices choices) =>
        await start.SubmitAsync(choices) ? choices : null;

    internal static (PrinterPageViewModel Page, FakeCommands Commands, PrinterStatusWidget Item) Create(
        ConnectorCapabilities capabilities = ConnectorCapabilities.None,
        INotificationService? notifications = null,
        PrintHistoryViewModel? history = null,
        UniversalPrinterState state = UniversalPrinterState.Idle,
        WorkspacePermissions? permissions = null,
        Exception? cameraFailure = null)
    {
        var commands = new FakeCommands { CameraFailure = cameraFailure };
        commands.ConnectorList.Add(new ConnectorDescriptor(ConnectorId, "Acme printer", "1.0.0", "Acme", capabilities, []));
        var item = new PrinterStatusWidget { Id = Guid.NewGuid(), Name = "Voron", State = state, ConnectorId = ConnectorId, AgentId = commands.AgentId };
        var card = new PrinterDashboardCardViewModel(item, commands, new ByteArrayImageCache(), permissions: permissions, connectors: commands.Catalog(), notifications: notifications)
        {
            // No one answers a dialog in a headless test: the user confirms with the defaults.
            AskToStart = start => ConfirmAsync(start, new PrintStartChoices()),
        };

        // The card reads the actions too, for its pinned ones; the tests count what the page reads.
        commands.ActionRequests = 0;
        return (new PrinterPageViewModel(card, () => { }, new InMemorySettingsStore(), notifications, history), commands, item);
    }

    [Fact]
    public void The_motion_card_follows_a_filament_change_that_was_running_when_the_page_opened()
    {
        var (opened, commands, item) = Create(ConnectorCapabilities.Motion);
        Send(changing: true);
        Assert.True(opened.Motion.IsChangingFilament);

        var card = new PrinterDashboardCardViewModel(item, commands, new ByteArrayImageCache(), connectors: commands.Catalog());
        var page = new PrinterPageViewModel(card, () => { }, new InMemorySettingsStore());
        Assert.True(page.Motion.IsChangingFilament);

        Send(changing: false);
        Assert.False(page.Motion.IsChangingFilament);

        void Send(bool changing) => WeakReferenceMessenger.Default.Send(
            new PrinterTelemetryData(new PrinterTelemetry(item.Id) { State = UniversalPrinterState.Idle, IsChangingFilament = changing }), item.Id);
    }

    [Fact]
    public async Task A_print_starts_with_what_the_user_chose_in_the_start_dialog()
    {
        var (page, commands, _) = Create();
        commands.Files.Add(File("benchy.gcode.3mf"));
        var choices = new PrintStartChoices(2);
        page.Card.AskToStart = start => ConfirmAsync(start, choices);
        page.SelectedTabIndex = (int)PrinterPageTab.Files;

        await page.FileRows[0].PrintCommand.ExecuteAsync(null);

        Assert.Same(choices, Assert.Single(commands.StartChoices));
        Assert.Equal((int)PrinterPageTab.Overview, page.SelectedTabIndex);
    }

    [Fact]
    public async Task The_file_list_stops_reading_while_the_start_dialog_is_open()
    {
        var (page, commands, _) = Create();
        commands.Files.Add(File("benchy.gcode.3mf"));
        bool? pausedWhileAsking = null;
        page.Card.AskToStart = _ =>
        {
            pausedWhileAsking = page.Files.IsFillPaused;
            return Task.FromResult<PrintStartChoices?>(null);
        };
        page.SelectedTabIndex = (int)PrinterPageTab.Files;
        await page.Files.LoadDataCommand.ExecuteAsync(null);

        await page.FileRows[0].PrintCommand.ExecuteAsync(null);

        Assert.True(pausedWhileAsking);
        Assert.False(page.Files.IsFillPaused);
    }

    [Fact]
    public async Task A_start_the_user_cancels_sends_nothing_and_stays_on_the_files()
    {
        var (page, commands, _) = Create();
        commands.Files.Add(File("benchy.gcode.3mf"));
        page.Card.AskToStart = _ => Task.FromResult<PrintStartChoices?>(null);
        page.SelectedTabIndex = (int)PrinterPageTab.Files;

        await page.FileRows[0].PrintCommand.ExecuteAsync(null);

        Assert.Empty(commands.Started);
        Assert.Equal((int)PrinterPageTab.Files, page.SelectedTabIndex);
    }

    [Fact]
    public async Task Closing_the_start_dialog_stops_reading_the_file()
    {
        var (page, commands, _) = Create();
        commands.Files.Add(File("benchy.gcode.3mf"));
        var readCancelled = new TaskCompletionSource();
        commands.PlanSource = async ct =>
        {
            // A registration on the token could be disposed by Task.Delay's cancellation before it ran.
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                readCancelled.SetResult();
                throw;
            }

            return null;
        };
        page.Card.AskToStart = start =>
        {
            // The dialog starts the read and the user cancels before it ends.
            _ = start.LoadCommand.ExecuteAsync(null);
            return Task.FromResult<PrintStartChoices?>(null);
        };
        page.SelectedTabIndex = (int)PrinterPageTab.Files;

        await page.FileRows[0].PrintCommand.ExecuteAsync(null);

        await readCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Empty(commands.Started);
    }

    [Fact]
    public async Task A_start_that_was_not_confirmed_is_reported_to_the_user_and_does_not_escape_from_the_button()
    {
        var notifications = new RecordingNotifications();
        var (page, commands, _) = Create(notifications: notifications);
        commands.Files.Add(File("benchy.gcode"));
        commands.StartFailure = new UnconfirmedCommandException("The printer did not answer.");
        page.SelectedTabIndex = (int)PrinterPageTab.Files;

        await page.FileRows[0].PrintCommand.ExecuteAsync(null);

        Assert.Equal([("The print could not be started", "The printer did not answer.")], notifications.Errors);
        Assert.Equal((int)PrinterPageTab.Files, page.SelectedTabIndex);
    }

    [Fact]
    public async Task A_print_that_fails_unexpectedly_shows_a_general_message_and_not_the_internal_one()
    {
        var notifications = new RecordingNotifications();
        var (page, commands, _) = Create(notifications: notifications);
        commands.Files.Add(File("benchy.gcode"));
        commands.StartFailure = new InvalidOperationException("secret internal detail");
        page.SelectedTabIndex = (int)PrinterPageTab.Files;

        await page.FileRows[0].PrintCommand.ExecuteAsync(null);

        var (Title, Message) = Assert.Single(notifications.Errors);
        Assert.Equal("The print could not be started", Title);
        Assert.DoesNotContain("secret", Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_print_that_fails_without_anyone_listening_still_does_not_escape()
    {
        var (page, commands, _) = Create();
        commands.Files.Add(File("benchy.gcode"));
        commands.StartFailure = new InvalidOperationException("boom");
        page.SelectedTabIndex = (int)PrinterPageTab.Files;

        await page.FileRows[0].PrintCommand.ExecuteAsync(null);
    }

    private static PrintMetadata File(string name) => new(name, 1024, "PLA", 0.4, 600);

    [Fact]
    public void Nothing_is_requested_from_the_printer_until_a_tab_that_needs_it_is_shown()
    {
        var (_, commands, _) = Create();

        Assert.Equal(0, commands.FileRequests);
        Assert.Equal(0, commands.EventRequests);
    }

    [Fact]
    public void Showing_the_Files_tab_loads_the_files_each_time()
    {
        var (page, commands, _) = Create();
        commands.Files.Add(File("benchy.gcode"));

        page.SelectedTabIndex = (int)PrinterPageTab.Files;
        page.SelectedTabIndex = (int)PrinterPageTab.Overview;
        page.SelectedTabIndex = (int)PrinterPageTab.Files;

        Assert.Equal(2, commands.FileRequests);
        Assert.Equal(["benchy.gcode"], page.Files.Files.Select(f => f.Metadata.FileName));
    }

    [Fact]
    public void Showing_the_Events_tab_loads_the_events_only_once()
    {
        var (page, commands, _) = Create();

        page.SelectedTabIndex = (int)PrinterPageTab.Events;
        page.SelectedTabIndex = (int)PrinterPageTab.Overview;
        page.SelectedTabIndex = (int)PrinterPageTab.Events;

        Assert.Equal(1, commands.EventRequests);
        Assert.True(page.PrinterEvents.IsLoaded);
    }

    [Fact]
    public void Showing_the_Overview_tab_asks_the_printer_for_nothing()
    {
        var (page, commands, _) = Create();

        page.SelectedTabIndex = (int)PrinterPageTab.Files;
        page.SelectedTabIndex = (int)PrinterPageTab.Overview;

        Assert.Equal(1, commands.FileRequests);
        Assert.Equal(0, commands.EventRequests);
    }

    [Fact]
    public void The_connector_name_falls_back_to_its_id_when_no_connector_with_that_id_is_loaded()
    {
        var (page, _, item) = Create();
        item.ConnectorId = "some.connector";

        Assert.Equal("some.connector", page.ConnectorName);
    }

    [Fact]
    public void A_printer_is_asked_for_its_camera_only_when_its_connector_can_show_one_and_again_when_it_is_back_online()
    {
        Assert.Equal(0, Create(ConnectorCapabilities.PrintControl).Commands.CameraRequests);

        var (page, commands, item) = Create(ConnectorCapabilities.Camera, state: UniversalPrinterState.Offline);
        Assert.Equal(1, commands.CameraRequests);
        Assert.False(page.Camera.IsAvailable);

        commands.Camera = new PrinterCamera();
        item.State = UniversalPrinterState.Idle;

        Assert.Equal(2, commands.CameraRequests);
        Assert.True(page.Camera.IsAvailable);
    }

    [Theory]
    [InlineData(UniversalPrinterState.Connecting)]
    [InlineData(UniversalPrinterState.Offline)]
    public void A_page_opened_before_the_printer_has_connected_shows_the_camera_once_it_has(UniversalPrinterState opened)
    {
        var (page, commands, item) = Create(
            ConnectorCapabilities.Camera, state: opened, cameraFailure: new NotFoundException("The printer is not connected."));
        Assert.Equal(1, commands.CameraRequests);
        item.State = opened == UniversalPrinterState.Offline ? UniversalPrinterState.Connecting : UniversalPrinterState.Offline;
        item.State = UniversalPrinterState.Connecting;
        Assert.False(page.Camera.IsAvailable);

        commands.CameraFailure = null;
        commands.Camera = new PrinterCamera();
        item.State = UniversalPrinterState.Idle;

        Assert.True(page.Camera.IsAvailable);
    }

    [Fact]
    public void The_console_tab_is_offered_only_for_a_connector_that_reports_a_console()
    {
        Assert.True(Create(ConnectorCapabilities.PrintControl | ConnectorCapabilities.Console).Page.HasConsole);
        Assert.False(Create(ConnectorCapabilities.PrintControl).Page.HasConsole);
    }

    [Fact]
    public void Showing_the_Console_tab_loads_the_console_only_once()
    {
        var (page, commands, _) = Create(ConnectorCapabilities.Console);

        page.SelectedTabIndex = (int)PrinterPageTab.Console;
        page.SelectedTabIndex = (int)PrinterPageTab.Overview;
        page.SelectedTabIndex = (int)PrinterPageTab.Console;

        Assert.Equal(1, commands.ConsoleRequests);
        Assert.True(page.PrinterConsole.IsLoaded);
    }

    [Fact]
    public void A_printer_without_a_console_is_never_asked_for_one()
    {
        var (page, commands, _) = Create(ConnectorCapabilities.PrintControl);

        page.SelectedTabIndex = (int)PrinterPageTab.Console;

        Assert.Equal(0, commands.ConsoleRequests);
    }

    [Fact]
    public async Task The_console_follows_Expert_mode_while_the_page_is_open_and_stops_following_when_it_closes()
    {
        var store = new InMemorySettingsStore(new ClientSettings { IsExpertMode = true });
        var commands = new FakeCommands();
        commands.ConnectorList.Add(new ConnectorDescriptor(
            ConnectorId, "Acme printer", "1.0.0", "Acme", ConnectorCapabilities.Console | ConnectorCapabilities.ConsoleCommands, []));
        var item = new PrinterStatusWidget { Id = Guid.NewGuid(), ConnectorId = ConnectorId, AgentId = commands.AgentId };
        var page = new PrinterPageViewModel(new PrinterDashboardCardViewModel(item, commands, new ByteArrayImageCache(), connectors: commands.Catalog()), () => { }, store);

        Assert.True(page.PrinterConsole.IsExpertMode);
        Assert.True(page.PrinterConsole.CanSend);

        await store.UpdateAsync(s => s with { IsExpertMode = false }, TestContext.Current.CancellationToken);
        Assert.False(page.PrinterConsole.CanSend);
        Assert.True(page.PrinterConsole.ShowExpertModeHint);

        page.Stop();
        await store.UpdateAsync(s => s with { IsExpertMode = true }, TestContext.Current.CancellationToken);
        Assert.False(page.PrinterConsole.IsExpertMode);
    }

    [Fact]
    public async Task A_page_opened_while_Expert_mode_was_saving_turns_it_off_again_when_the_save_fails()
    {
        var store = new HeldSettingsStore();
        var saving = store.UpdateAsync(s => s with { IsExpertMode = true }, TestContext.Current.CancellationToken);
        var commands = new FakeCommands();
        commands.ConnectorList.Add(new ConnectorDescriptor(
            ConnectorId, "Acme printer", "1.0.0", "Acme", ConnectorCapabilities.Console | ConnectorCapabilities.ConsoleCommands, []));
        var item = new PrinterStatusWidget { Id = Guid.NewGuid(), ConnectorId = ConnectorId, AgentId = commands.AgentId };
        var page = new PrinterPageViewModel(new PrinterDashboardCardViewModel(item, commands, new ByteArrayImageCache(), connectors: commands.Catalog()), () => { }, store);
        Assert.True(page.PrinterConsole.CanSend);

        (await store.NextSaveAsync()).SetException(new IOException("Disk full."));
        await Assert.ThrowsAsync<IOException>(() => saving);

        Assert.False(page.PrinterConsole.IsExpertMode);
        Assert.False(page.PrinterActions.IsExpertMode);
    }

    [Fact]
    public void A_connector_that_only_reports_a_console_offers_no_command_box()
    {
        var store = new InMemorySettingsStore(new ClientSettings { IsExpertMode = true });
        var commands = new FakeCommands();
        commands.ConnectorList.Add(new ConnectorDescriptor(ConnectorId, "Acme printer", "1.0.0", "Acme", ConnectorCapabilities.Console, []));
        var item = new PrinterStatusWidget { Id = Guid.NewGuid(), ConnectorId = ConnectorId, AgentId = commands.AgentId };
        var page = new PrinterPageViewModel(new PrinterDashboardCardViewModel(item, commands, new ByteArrayImageCache(), connectors: commands.Catalog()), () => { }, store);

        Assert.True(page.HasConsole);
        Assert.False(page.PrinterConsole.SupportsCommands);
        Assert.False(page.PrinterConsole.CanSend);
        Assert.False(page.PrinterConsole.ShowExpertModeHint);
    }

    [Fact]
    public void A_connector_that_runs_users_actions_without_a_console_lets_them_be_written()
    {
        var store = new InMemorySettingsStore(new ClientSettings { IsExpertMode = true });
        var commands = new FakeCommands();
        commands.ConnectorList.Add(new ConnectorDescriptor(ConnectorId, "Acme printer", "1.0.0", "Acme", ConnectorCapabilities.UserActions, []));
        var item = new PrinterStatusWidget { Id = Guid.NewGuid(), ConnectorId = ConnectorId, AgentId = commands.AgentId };
        var page = new PrinterPageViewModel(new PrinterDashboardCardViewModel(item, commands, new ByteArrayImageCache(), connectors: commands.Catalog()), () => { }, store);

        Assert.True(page.HasActions);
        Assert.True(page.PrinterActions.CanEditUserActions);
        Assert.False(page.PrinterActions.ShowExpertModeHint);
        Assert.False(page.HasConsole);

        page.PrinterActions.IsExpertMode = false;

        Assert.False(page.PrinterActions.CanEditUserActions);
        Assert.True(page.PrinterActions.ShowExpertModeHint);
    }

    [Fact]
    public void Stopping_the_page_stops_the_console_too()
    {
        var (page, _, item) = Create(ConnectorCapabilities.Console);
        Assert.True(WeakReferenceMessenger.Default.IsRegistered<PrinterConsoleData, Guid>(page.PrinterConsole, item.Id));

        page.Stop();

        Assert.False(WeakReferenceMessenger.Default.IsRegistered<PrinterConsoleData, Guid>(page.PrinterConsole, item.Id));
    }

    [Fact]
    public void A_printer_without_files_is_shown_as_empty_not_as_a_failure()
    {
        var (page, _, _) = Create();

        page.SelectedTabIndex = (int)PrinterPageTab.Files;

        Assert.True(page.Files.IsEmpty);
        Assert.False(page.Files.HasError);
    }

    [Fact]
    public async Task A_failed_file_load_is_reported_by_the_tab_and_not_as_an_empty_printer()
    {
        var (page, commands, _) = Create();
        commands.FilesFailure = new InvalidOperationException("boom");

        // Not rethrown: the command runs from the Try again button, where an escaping exception would end the app.
        await page.Files.LoadDataCommand.ExecuteAsync(null);

        Assert.True(page.Files.HasError);
        Assert.True(page.Files.IsErrorVisible);
        Assert.Equal("The files could not be loaded.", page.Files.ErrorMessage);
        Assert.False(page.Files.IsEmpty);
    }

    [Fact]
    public void An_offline_printer_is_not_asked_for_its_files_and_offers_no_retry()
    {
        var (page, commands, item) = Create();
        item.State = UniversalPrinterState.Offline;

        page.SelectedTabIndex = (int)PrinterPageTab.Files;

        Assert.Equal(0, commands.FileRequests);
        Assert.True(page.Files.IsOffline);
        Assert.False(page.Files.LoadDataCommand.CanExecute(null));
        Assert.False(page.Files.IsErrorVisible);
        Assert.False(page.Files.IsEmpty);
    }

    [Fact]
    public void A_failure_shown_before_the_printer_went_offline_no_longer_offers_a_retry()
    {
        var (page, commands, item) = Create();
        commands.FilesFailure = new NotFoundException("The printer is not connected.");
        page.SelectedTabIndex = (int)PrinterPageTab.Files;
        Assert.True(page.Files.IsErrorVisible);

        item.State = UniversalPrinterState.Offline;

        Assert.False(page.Files.IsErrorVisible);
        Assert.True(page.Files.IsOffline);
    }

    [Fact]
    public void The_files_are_loaded_when_the_printer_comes_back_while_their_tab_is_shown()
    {
        var (page, commands, item) = Create();
        item.State = UniversalPrinterState.Offline;
        page.SelectedTabIndex = (int)PrinterPageTab.Files;
        commands.Files.Add(File("benchy.gcode"));

        item.State = UniversalPrinterState.Idle;

        Assert.Equal(1, commands.FileRequests);
        Assert.False(page.Files.IsOffline);
        Assert.Equal(["benchy.gcode"], page.FileRows.Select(r => r.File.Metadata.FileName));
    }

    [Fact]
    public void A_printer_whose_connector_is_unavailable_is_treated_as_offline()
    {
        var (page, commands, item) = Create();
        item.IsConnectorAvailable = false;

        page.SelectedTabIndex = (int)PrinterPageTab.Files;

        Assert.True(page.Files.IsOffline);
        Assert.Equal(0, commands.FileRequests);
    }

    [Fact]
    public void Every_file_is_a_row_and_the_rows_follow_the_file_list()
    {
        var (page, commands, _) = Create();
        commands.Files.Add(File("benchy.gcode"));
        commands.Files.Add(File("cube.gcode"));

        page.SelectedTabIndex = (int)PrinterPageTab.Files;
        Assert.Equal(["benchy.gcode", "cube.gcode"], page.FileRows.Select(r => r.File.Metadata.FileName));

        commands.Files.RemoveAt(0);
        page.SelectedTabIndex = (int)PrinterPageTab.Overview;
        page.SelectedTabIndex = (int)PrinterPageTab.Files;

        Assert.Equal(["cube.gcode"], page.FileRows.Select(r => r.File.Metadata.FileName));
    }

    [Fact]
    public void A_row_can_print_only_while_the_printer_is_ready()
    {
        var (page, commands, item) = Create();
        commands.Files.Add(File("benchy.gcode"));
        page.SelectedTabIndex = (int)PrinterPageTab.Files;
        var row = Assert.Single(page.FileRows);

        Assert.True(row.PrintCommand.CanExecute(null));

        item.State = UniversalPrinterState.Printing;
        Assert.False(row.PrintCommand.CanExecute(null));

        item.State = UniversalPrinterState.Completed;
        Assert.True(row.PrintCommand.CanExecute(null));
        Assert.Empty(commands.Started);
    }

    [Fact]
    public async Task Printing_from_a_row_starts_that_file_and_returns_to_the_overview()
    {
        var (page, commands, item) = Create();
        commands.Files.Add(File("benchy.gcode"));
        commands.Files.Add(File("cube.gcode"));
        page.SelectedTabIndex = (int)PrinterPageTab.Files;

        await page.FileRows[1].PrintCommand.ExecuteAsync(null);

        Assert.Equal(["cube.gcode"], commands.Started);
        Assert.Equal("cube.gcode", item.PrintFileName);
        Assert.Equal((int)PrinterPageTab.Overview, page.SelectedTabIndex);
    }

    [Theory]
    [InlineData("PLA", 0.4, "PLA • {n} mm")]
    [InlineData("PETG", null, "PETG")]
    [InlineData(null, 0.6, "{n} mm")]
    [InlineData("", null, "")]
    public void A_row_shows_material_and_nozzle_under_the_name(string? material, double? nozzle, string expected)
    {
        var file = new PrintMetadataListItem(new PrintMetadata("a.gcode", 1, material, nozzle, 60), []);
        var row = new PrinterFileRowViewModel(file, (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, () => true);

        // The nozzle follows the user's number format (a comma in many languages), so the expectation does too.
        var nozzleText = nozzle?.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture) ?? string.Empty;
        Assert.Equal(expected.Replace("{n}", nozzleText, StringComparison.Ordinal), row.DetailsText);
    }

    [Fact]
    public void Stopping_the_page_stops_listening_for_the_printers_events()
    {
        var (page, _, item) = Create();
        Assert.True(WeakReferenceMessenger.Default.IsRegistered<PrinterEventData, Guid>(page.PrinterEvents, item.Id));

        page.Stop();
        page.Stop();

        Assert.False(WeakReferenceMessenger.Default.IsRegistered<PrinterEventData, Guid>(page.PrinterEvents, item.Id));
    }

    [Fact]
    public void A_stopped_page_does_not_load_the_events_when_its_tab_is_shown()
    {
        var (page, commands, _) = Create();
        page.Stop();

        page.SelectedTabIndex = (int)PrinterPageTab.Events;

        Assert.Equal(0, commands.EventRequests);
    }

    [Fact]
    public void An_AppException_from_the_printer_is_shown_with_its_own_message()
    {
        var (page, commands, _) = Create();
        commands.FilesFailure = new NotFoundException("Printer not found");

        page.SelectedTabIndex = (int)PrinterPageTab.Files;

        Assert.Equal("Printer not found", page.Files.ErrorMessage);
    }
}
