using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Printers;
using OctaGrid.Protocol.PrintHistory;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// The Print history page: what the workspace's prints add up to over a time range, and the prints themselves, newest
/// first, a page at a time as the list is scrolled. Both follow the same filters, and the prints are read again when a
/// print job changes. The statistics are read only while their section is open, or to list the materials to filter by.
/// </summary>
public partial class PrintHistoryViewModel : ViewModelBase, IDialogParticipant
{
    // How many printers and materials the statistics list until all are asked for.
    private const int TopTotals = 5;

    private readonly ApplicationState _appState;
    private readonly ChangeReload _changeReload;
    private readonly ChangeReload _printerReload;
    private readonly HashSet<string> _durationNotes = [];
    private readonly HashSet<string> _filamentNotes = [];
    private readonly IPrintHistoryClient _client;
    private readonly IByteArrayImageCache _images;
    private readonly ILogger<PrintHistoryViewModel> _logger;
    private readonly IPrintersClient? _printers;
    private readonly TimeProvider _time;

    private string? _cursor;
    private bool _loaded;
    private int _loads;
    private CancellationTokenSource? _pictures;
    private int _printerLists;
    private bool _printerListFailed;
    private bool _quiet;
    private int _statisticsLoads;
    private bool _statisticsStale = true;
    private bool _stopped;
    private Guid? _workspaceId;

    public PrintHistoryViewModel(
        IPrintHistoryClient client,
        ApplicationState appState,
        IByteArrayImageCache images,
        ILogger<PrintHistoryViewModel>? logger = null,
        IPrintersClient? printers = null,
        TimeProvider? time = null,
        PrintRepeatServices? repeat = null,
        WorkspacePermissions? permissions = null,
        INotificationService? notifications = null)
    {
        _client = client;
        _appState = appState;
        _images = images;
        _printers = printers;
        _time = time ?? TimeProvider.System;
        _repeat = repeat;
        Permissions = permissions ?? WorkspacePermissions.Unrestricted;
        _notifications = notifications;
        _logger = logger ?? NullLogger<PrintHistoryViewModel>.Instance;
        SelectedRange = Ranges[1];
        SelectedOutcome = Outcomes[0];
        AskToStart = ShowStartDialogAsync;
        AskToConfirm = ShowConfirmAsync;
        Jobs.CollectionChanged += (_, e) =>
        {
            UpdateSelection();
            UpdateNotes(e);
        };
        Permissions.Changed += OnPermissionsChanged;
        _changeReload = new ChangeReload(ReloadForChangesAsync, _time);
        _printerReload = new ChangeReload(ReloadPrintersAsync, _time);
        WeakReferenceMessenger.Default.Register<PrintJobEntityChanged>(this, HandlePrintJobChanged);
        WeakReferenceMessenger.Default.Register<PrinterEntityUpsert>(this, (_, message) => HandlePrinterChanged(message.Value));
        WeakReferenceMessenger.Default.Register<PrinterEntityDelete>(this, (_, message) => HandlePrinterChanged(message.Value));
    }

    public IReadOnlyList<PrintHistoryRange> Ranges => PrintHistoryRange.All;

    public IReadOnlyList<OutcomeHistoryFilter> Outcomes => OutcomeHistoryFilter.All;

    [ObservableProperty]
    public partial PrintHistoryRange SelectedRange { get; set; }

    [ObservableProperty]
    public partial OutcomeHistoryFilter SelectedOutcome { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrinterChoices))]
    public partial IReadOnlyList<PrinterHistoryFilter> Printers { get; private set; } = [PrinterHistoryFilter.Any];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SearchedPrinter))]
    public partial PrinterHistoryFilter SelectedPrinter { get; set; } = PrinterHistoryFilter.Any;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaterialChoices), nameof(MaterialPlaceholder))]
    public partial IReadOnlyList<MaterialHistoryFilter> Materials { get; private set; } = [MaterialHistoryFilter.Any];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SearchedMaterial))]
    public partial MaterialHistoryFilter SelectedMaterial { get; set; } = MaterialHistoryFilter.Any;

    // Statistics

    /// <summary>The statistics section is open. They are read when it is opened, if they changed since the last read.</summary>
    [ObservableProperty]
    public partial bool IsStatisticsExpanded { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatistics))]
    public partial PrintTotalsViewModel? Totals { get; private set; }

    public bool HasStatistics => Totals is not null && !IsStatisticsLoading && !HasStatisticsError;

    /// <summary>Every printer's totals, most prints first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownPrinterTotals), nameof(HasMorePrinters), nameof(ShowAllPrintersText))]
    public partial IReadOnlyList<PrintTotalsViewModel> PrinterTotals { get; private set; } = [];

    /// <summary>Every material's totals, most prints first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownMaterialTotals), nameof(HasMoreMaterials), nameof(ShowAllMaterialsText))]
    public partial IReadOnlyList<PrintTotalsViewModel> MaterialTotals { get; private set; } = [];

    /// <summary>All printers' totals are shown rather than the top few.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownPrinterTotals), nameof(ShowAllPrintersText))]
    public partial bool ShowAllPrinters { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownMaterialTotals), nameof(ShowAllMaterialsText))]
    public partial bool ShowAllMaterials { get; set; }

    public IReadOnlyList<PrintTotalsViewModel> ShownPrinterTotals => Top(PrinterTotals, ShowAllPrinters);

    public IReadOnlyList<PrintTotalsViewModel> ShownMaterialTotals => Top(MaterialTotals, ShowAllMaterials);

    public bool HasMorePrinters => PrinterTotals.Count > TopTotals;

    public bool HasMoreMaterials => MaterialTotals.Count > TopTotals;

    public string ShowAllPrintersText => ShowAllPrinters ? $"Show top {TopTotals}" : $"Show all {PrinterTotals.Count} printers";

    public string ShowAllMaterialsText => ShowAllMaterials ? $"Show top {TopTotals}" : $"Show all {MaterialTotals.Count} materials";

    /// <summary>The printers to search in the printer filter; none chosen means all printers.</summary>
    public IReadOnlyList<PrinterHistoryFilter> PrinterChoices => [.. Printers.Where(p => p.PrinterId is not null)];

    /// <summary>The printer chosen in the searchable filter, or null for all printers.</summary>
    public PrinterHistoryFilter? SearchedPrinter
    {
        get => SelectedPrinter.PrinterId is null ? null : SelectedPrinter;
        set => SelectedPrinter = value ?? PrinterHistoryFilter.Any;
    }

    /// <summary>The materials to search in the material filter; none chosen means all materials.</summary>
    public IReadOnlyList<MaterialHistoryFilter> MaterialChoices => [.. Materials.Where(m => m.Material is not null)];

    public string MaterialPlaceholder =>
        IsStatisticsLoading && MaterialChoices.Count == 0 ? "Loading materials…" : MaterialHistoryFilter.Any.Label;

    /// <summary>The material chosen in the searchable filter, or null for all materials.</summary>
    public MaterialHistoryFilter? SearchedMaterial
    {
        get => SelectedMaterial.Material is null ? null : SelectedMaterial;
        set => SelectedMaterial = value ?? MaterialHistoryFilter.Any;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatistics), nameof(MaterialPlaceholder))]
    public partial bool IsStatisticsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatisticsError), nameof(HasStatistics))]
    public partial string? StatisticsError { get; private set; }

    public bool HasStatisticsError => StatisticsError is not null;

    // List

    public ObservableCollection<PrintJobRowViewModel> Jobs { get; } = [];

    /// <summary>The different <see cref="PrintJobRowViewModel.DurationNote" /> of the loaded prints, one per line: how wide the column has to be.</summary>
    public string DurationNotes => string.Join('\n', _durationNotes);

    /// <summary>As <see cref="DurationNotes" />, for <see cref="PrintJobRowViewModel.FilamentNote" />.</summary>
    public string FilamentNotes => string.Join('\n', _filamentNotes);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(IsEmpty))]
    public partial string? ErrorMessage { get; private set; }

    public bool HasError => ErrorMessage is not null;

    /// <summary>The prints were read and none fits the filters.</summary>
    public bool IsEmpty => _loaded && !IsLoading && !HasError && Jobs.Count == 0;

    /// <summary>"No prints yet" when nothing is filtered out, otherwise that no print fits.</summary>
    public string EmptyTitle => IsFiltered ? "No prints match" : "No prints yet";

    public string EmptyMessage => (IsFiltered, IsPrinterFixed) switch
    {
        (true, true) => "Try another time range, outcome or material.",
        (true, false) => "Try another time range, printer, outcome or material.",
        (false, true) => "Prints show up here as this printer starts them.",
        (false, false) => "Prints show up here as your printers start them.",
    };

    private bool IsFiltered =>
        SelectedRange.Span is not null || (SelectedPrinter.PrinterId is not null && !IsPrinterFixed)
        || SelectedOutcome.Outcome is not null || SelectedMaterial.Material is not null;

    /// <summary>More prints than are shown fit the filters.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreCommand))]
    public partial bool HasMore { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreCommand))]
    public partial bool IsLoadingMore { get; private set; }

    /// <summary>Why the next prints could not be read; they can be asked for again.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLoadMoreError))]
    public partial string? LoadMoreError { get; private set; }

    public bool HasLoadMoreError => LoadMoreError is not null;

    /// <summary>The newest read of the page, also one a filter change or a change notice started; for tests.</summary>
    internal Task Reloading { get; private set; } = Task.CompletedTask;

    /// <summary>The newest read of the statistics; for tests.</summary>
    internal Task StatisticsReading { get; private set; } = Task.CompletedTask;

    /// <summary>The pictures of the rows shown, being read; for tests.</summary>
    internal Task PicturesLoading { get; private set; } = Task.CompletedTask;

    /// <summary>The history shows one printer's prints only, and its printer can not be changed.</summary>
    public bool IsPrinterFixed { get; private init; }

    /// <summary>
    /// A history of one printer's prints, as the printer page shows it. It reads on its own and has to be stopped.
    /// </summary>
    public PrintHistoryViewModel ForPrinter(Guid printerId, string printerName)
    {
        var history = new PrintHistoryViewModel(_client, _appState, _images, _logger, printers: null, _time, _repeat, Permissions, _notifications) { IsPrinterFixed = true };
        history.ShowPrinter(printerId, printerName);
        return history;
    }

    /// <summary>
    /// Stops following print job changes, permission changes and reading pictures, as when the printer page is closed.
    /// </summary>
    public void Stop()
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);
        Permissions.Changed -= OnPermissionsChanged;
        _stopped = true;
        _changeReload.Stop();
        _printerReload.Stop();
        // A read under way would otherwise go on to read the pictures of its rows.
        _loads++;
        _statisticsLoads++;
        _pictures?.Cancel();
    }

    [RelayCommand]
    private void ToggleAllPrinters() => ShowAllPrinters = !ShowAllPrinters;

    [RelayCommand]
    private void ToggleAllMaterials() => ShowAllMaterials = !ShowAllMaterials;

    /// <summary>Shows only the prints of the printer or material a row of the statistics is for.</summary>
    [RelayCommand(CanExecute = nameof(CanFilterBy))]
    private void FilterBy(PrintTotalsViewModel? totals)
    {
        if (totals?.PrinterId is { } printerId && !IsPrinterFixed)
        {
            ShowPrinter(printerId, totals.Name);
        }
        else if (totals?.Material is { } material)
        {
            var filter = Materials.FirstOrDefault(m => m.Material == material);
            if (filter is null)
            {
                filter = new MaterialHistoryFilter(material, material);
                Materials = [.. Materials, filter];
            }

            SelectedMaterial = filter;
        }
    }

    private static bool CanFilterBy(PrintTotalsViewModel? totals) => totals?.CanFilter == true;

    private static IReadOnlyList<PrintTotalsViewModel> MostPrintsFirst(IEnumerable<PrintTotalsViewModel> totals) =>
        [.. totals.OrderByDescending(t => t.Prints).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)];

    private static IReadOnlyList<PrintTotalsViewModel> Top(IReadOnlyList<PrintTotalsViewModel> totals, bool all) =>
        all ? totals : [.. totals.Take(TopTotals)];

    /// <summary>Shows only one printer's prints, as when the page is opened from that printer.</summary>
    public void ShowPrinter(Guid printerId, string printerName)
    {
        var filter = Printers.FirstOrDefault(p => p.PrinterId == printerId);
        if (filter is null)
        {
            filter = new PrinterHistoryFilter(printerName, printerId);
            Printers = [.. Printers, filter];
        }

        SelectedPrinter = filter;
    }

    partial void OnSelectedRangeChanged(PrintHistoryRange value) => FiltersChanged();

    // The statistics count every outcome, so they stay as they are.
    partial void OnSelectedOutcomeChanged(OutcomeHistoryFilter value) => FiltersChanged(changesStatistics: false);

    partial void OnSelectedPrinterChanged(PrinterHistoryFilter value) => FiltersChanged();

    partial void OnSelectedMaterialChanged(MaterialHistoryFilter value)
    {
        FiltersChanged();
        // While one was chosen the other materials were not read again, so they can be those of earlier filters.
        if (value.Material is null && !_quiet)
        {
            LoadMaterialsCommand.Execute(null);
        }
    }

    partial void OnIsStatisticsExpandedChanged(bool value)
    {
        if (value)
        {
            _ = ReadStatisticsAsync(keepShown: false, CancellationToken.None);
        }
    }

    /// <summary>Reads the materials to filter by, which come with the statistics, when that filter is opened.</summary>
    // Concurrent, so that a read of the last workspace does not hold up this one's; calls for the same read share it.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task LoadMaterials()
    {
        // With a material chosen the statistics are of that one only, and list no others.
        if (SelectedMaterial.Material is not null)
        {
            return;
        }

        // Only the call that starts a read reports its failure, and only while no newer read replaced it, so it is
        // reported once.
        var starts = _statisticsStale;
        var reading = ReadStatisticsAsync(keepShown: false, CancellationToken.None);
        var load = _statisticsLoads;
        await reading;
        if (starts && load == _statisticsLoads && StatisticsError is { } error && !IsStatisticsExpanded && !_stopped)
        {
            _notifications?.ShowError("Materials not loaded", error);
        }
    }

    private void FiltersChanged(bool changesStatistics = true)
    {
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyMessage));
        if (_loads > 0 && !_quiet)
        {
            _ = ReloadForFiltersAsync(changesStatistics);
        }
    }

    private async Task ReloadForChangesAsync()
    {
        try
        {
            // The rows can be shown while the rest of the first read is still under way.
            await ReloadAsync(CancellationToken.None, keepShown: _loaded || Jobs.Count > 0, withPrinters: _printerListFailed);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read the print history again after a print job changed");
        }
    }

    private async Task ReloadForFiltersAsync(bool changesStatistics)
    {
        try
        {
            await ReloadAsync(CancellationToken.None, changesStatistics: changesStatistics);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read the print history after a filter changed");
        }
    }

    /// <summary>Reads the page; what is shown already stays until the new read replaces it.</summary>
    [RelayCommand]
    private Task LoadData(CancellationToken cancellationToken) => ReloadAsync(cancellationToken, keepShown: _loaded);

    /// <summary>Reads the next page of prints, when the list is scrolled to its end.</summary>
    [RelayCommand(CanExecute = nameof(CanLoadMore))]
    private async Task LoadMore(CancellationToken cancellationToken)
    {
        if (_workspaceId is not { } workspaceId || _cursor is not { } cursor)
        {
            return;
        }

        var load = _loads;
        IsLoadingMore = true;
        LoadMoreError = null;
        try
        {
            var page = await _client.GetHistoryAsync(workspaceId, HistoryQuery() with { Cursor = cursor }, cancellationToken);
            if (load == _loads)
            {
                var rows = page.Jobs.Select(NewRow).ToList();
                foreach (var row in rows)
                {
                    Jobs.Add(row);
                }

                SetCursor(page.NextCursor);
                LoadPictures(rows, replace: false);
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Reading more of the print history was cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read more of the print history of workspace {WorkspaceId}", workspaceId);
            if (load == _loads)
            {
                LoadMoreError = ex is AppException ? ex.Message : "More prints could not be loaded.";
            }
        }
        finally
        {
            IsLoadingMore = false;
        }
    }

    private bool CanLoadMore() => HasMore && !IsLoadingMore;

    private Task ReloadAsync(CancellationToken cancellationToken, bool keepShown = false, bool withPrinters = true, bool changesStatistics = true)
    {
        var reload = ReadPageAsync(keepShown, withPrinters, changesStatistics, cancellationToken);
        Reloading = reload;
        return reload;
    }

    // Only the newest load is shown: a filter change and a change notice can ask at the same time.
    private async Task ReadPageAsync(bool keepShown, bool withPrinters, bool changesStatistics, CancellationToken cancellationToken)
    {
        // A delete that was running when the page stopped still asks for a read.
        if (_stopped || _appState.SelectedWorkspace is not { } workspace)
        {
            return;
        }

        if (_workspaceId != workspace.Id)
        {
            // Filters chosen before the first read (a printer the page was opened for) belong to this workspace.
            if (_workspaceId is not null)
            {
                ResetFilters();
            }

            _workspaceId = workspace.Id;
            keepShown = false;
            withPrinters = true;
            changesStatistics = true;
            _loaded = false;
            ClearJobs();
            // A read still under way is of the other workspace.
            _statisticsLoads++;
            IsStatisticsLoading = false;
            StatisticsError = null;
            Totals = null;
        }

        // A read that emptied the list and has not finished left nothing to keep.
        keepShown &= !IsLoading;
        var load = ++_loads;
        var shown = Jobs.Count;
        IsLoading = !keepShown;
        _statisticsStale |= changesStatistics;
        ErrorMessage = null;
        LoadMoreError = null;
        if (!keepShown)
        {
            ClearJobs();
        }

        var printers = withPrinters ? LoadPrintersAsync(workspace.Id, cancellationToken) : Task.CompletedTask;
        await Task.WhenAll(
            IsStatisticsExpanded ? ReadStatisticsAsync(keepShown, cancellationToken) : Task.CompletedTask,
            LoadFirstPageAsync(workspace.Id, load, keepShown ? Math.Clamp(shown, GetPrintHistoryQuery.DefaultLimit, GetPrintHistoryQuery.MaxLimit) : GetPrintHistoryQuery.DefaultLimit, keepShown, cancellationToken),
            printers);
        if (load == _loads)
        {
            _loaded = true;
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    // Reads the statistics unless what is shown, or being read, is still what the filters ask for.
    private Task ReadStatisticsAsync(bool keepShown, CancellationToken cancellationToken)
    {
        if (_statisticsStale && !_stopped && _workspaceId is { } workspaceId)
        {
            _statisticsStale = false;
            // After a failed read the totals can still be those of the filters before it.
            IsStatisticsLoading |= Totals is null || !keepShown || HasStatisticsError;
            StatisticsError = null;
            StatisticsReading = LoadStatisticsAsync(workspaceId, ++_statisticsLoads, cancellationToken);
        }

        return StatisticsReading;
    }

    private async Task LoadStatisticsAsync(Guid workspaceId, int load, CancellationToken cancellationToken)
    {
        try
        {
            var query = StatisticsQuery();
            var statistics = await _client.GetStatisticsAsync(workspaceId, query, cancellationToken);
            if (load != _statisticsLoads)
            {
                return;
            }

            Totals = new PrintTotalsViewModel(string.Empty, statistics.Totals);
            PrinterTotals = MostPrintsFirst(statistics.Printers.Select(p => new PrintTotalsViewModel(p.PrinterName, p.Totals, printerId: p.PrinterId)));
            MaterialTotals = MostPrintsFirst(statistics.Materials.Select(m => new PrintTotalsViewModel(m.MaterialType ?? "Not known", m.Totals, material: m.MaterialType)));
            // A material filter narrows the statistics to that material, so the other materials stay choosable. It can
            // have changed since the read started.
            if (query.MaterialTypes is null && SelectedMaterial.Material is null)
            {
                SetMaterials(statistics.Materials.Select(m => m.MaterialType).OfType<string>());
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Reading the print statistics was cancelled");
            _statisticsStale |= load == _statisticsLoads;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read the print statistics of workspace {WorkspaceId}", workspaceId);
            if (load == _statisticsLoads)
            {
                _statisticsStale = true;
                StatisticsError = ex is AppException ? ex.Message : "The statistics could not be loaded.";
            }
        }
        finally
        {
            if (load == _statisticsLoads)
            {
                IsStatisticsLoading = false;
            }
        }
    }

    private async Task LoadFirstPageAsync(Guid workspaceId, int load, int limit, bool keepShown, CancellationToken cancellationToken)
    {
        try
        {
            var page = await _client.GetHistoryAsync(workspaceId, HistoryQuery() with { Limit = limit }, cancellationToken);
            if (load != _loads)
            {
                return;
            }

            // More rows may be shown than one page holds. Those after the page's last print are kept with the cursor
            // that follows them, so the list keeps what was scrolled to.
            var tail = keepShown ? ShownAfter(page) : [];
            var cursor = tail.Count > 0 ? _cursor : page.NextCursor;
            // A print chosen to be deleted stays chosen when the page is read again.
            var selected = Jobs.Where(row => row.IsSelected).Select(row => row.Job.Id).ToHashSet();
            ClearJobs();
            var rows = page.Jobs.Select(NewRow).ToList();
            foreach (var row in rows)
            {
                row.IsSelected = row.CanDelete && selected.Contains(row.Job.Id);
            }

            foreach (var row in rows.Concat(tail))
            {
                Jobs.Add(row);
            }

            SetCursor(cursor);
            LoadPictures(rows, replace: true);
            LoadPictures(tail, replace: false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Reading the print history was cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read the print history of workspace {WorkspaceId}", workspaceId);
            if (load == _loads)
            {
                ErrorMessage = ex is AppException ? ex.Message : "The print history could not be loaded.";
            }
        }
        finally
        {
            if (load == _loads)
            {
                IsLoading = false;
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    // The rows shown below a newly read first page, when it ends on a print that is shown; none otherwise.
    private List<PrintJobRowViewModel> ShownAfter(PrintHistoryPage page)
    {
        if (page.NextCursor is null || page.Jobs.Count == 0)
        {
            return [];
        }

        var last = page.Jobs[^1].Id;
        var index = Jobs.ToList().FindIndex(row => row.Job.Id == last);
        return index < 0 ? [] : [.. Jobs.Skip(index + 1)];
    }

    // The printers to filter by are the workspace's. A history without the printers client (one printer's) offers
    // only the printer it was given.
    private async Task LoadPrintersAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        if (_printers is null)
        {
            return;
        }

        // Counted apart from the page's reads, because a printer change lists the printers without reading the page.
        var list = ++_printerLists;
        try
        {
            var printers = await _printers.GetPrintersListAsync(workspaceId, new GetPrintersQuery(Enabled: null), cancellationToken);
            if (list == _printerLists)
            {
                _printerListFailed = false;
                SetPrinters(printers.Select(p => new PrinterHistoryFilter(p.Name, p.Id)));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to list the printers to filter the print history by");
            if (list == _printerLists)
            {
                _printerListFailed = true;
            }
        }
    }

    private void SetPrinters(IEnumerable<PrinterHistoryFilter> printers)
    {
        var selected = SelectedPrinter;
        var list = printers.OrderBy(p => p.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (selected.PrinterId is not null && list.All(p => p.PrinterId != selected.PrinterId))
        {
            list.Add(selected);
        }

        Quietly(() =>
        {
            Printers = [PrinterHistoryFilter.Any, .. list];
            SelectedPrinter = Printers.First(p => p.PrinterId == selected.PrinterId);
        });
    }

    private void SetMaterials(IEnumerable<string> materials)
    {
        var selected = SelectedMaterial;
        var list = materials.Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCultureIgnoreCase)
            .Select(m => new MaterialHistoryFilter(m, m))
            .ToList();
        Quietly(() =>
        {
            Materials = [MaterialHistoryFilter.Any, .. list];
            SelectedMaterial = Materials.FirstOrDefault(m => m.Material == selected.Material) ?? MaterialHistoryFilter.Any;
        });
    }

    // A printer's own history keeps its printer.
    private void ResetFilters() =>
        Quietly(() =>
        {
            var printer = IsPrinterFixed ? SelectedPrinter : PrinterHistoryFilter.Any;
            Printers = printer.PrinterId is null ? [PrinterHistoryFilter.Any] : [PrinterHistoryFilter.Any, printer];
            SelectedPrinter = printer;
            Materials = [MaterialHistoryFilter.Any];
            SelectedMaterial = MaterialHistoryFilter.Any;
        });

    // Changes the filter lists without reading again for each change they cause.
    private void Quietly(Action change)
    {
        _quiet = true;
        try
        {
            change();
        }
        finally
        {
            _quiet = false;
        }
    }

    private GetPrintHistoryQuery HistoryQuery() =>
        new()
        {
            PrinterIds = SelectedPrinter.PrinterId is { } printerId ? [printerId] : null,
            Outcomes = SelectedOutcome.Outcome is { } outcome ? [outcome] : null,
            MaterialTypes = SelectedMaterial.Material is { } material ? [material] : null,
            From = From(),
        };

    // Outcome is not a statistics filter: the statistics count every outcome.
    private GetPrintStatisticsQuery StatisticsQuery() =>
        new()
        {
            PrinterIds = SelectedPrinter.PrinterId is { } printerId ? [printerId] : null,
            MaterialTypes = SelectedMaterial.Material is { } material ? [material] : null,
            From = From(),
        };

    private DateTimeOffset? From() => SelectedRange.Span is { } span ? _time.GetUtcNow() - span : null;

    private void SetCursor(string? cursor)
    {
        _cursor = cursor;
        HasMore = cursor is not null;
    }

    // Rows are added one by one, so an added row must not read all the others again: a long history would freeze.
    private void UpdateNotes(NotifyCollectionChangedEventArgs e)
    {
        var added = e.Action == NotifyCollectionChangedAction.Add;
        IReadOnlyList<PrintJobRowViewModel> rows = added ? [.. e.NewItems!.Cast<PrintJobRowViewModel>()] : Jobs;
        if (UpdateNotes(_durationNotes, rows.Select(row => row.DurationNote), keep: added))
        {
            OnPropertyChanged(nameof(DurationNotes));
        }

        if (UpdateNotes(_filamentNotes, rows.Select(row => row.FilamentNote), keep: added))
        {
            OnPropertyChanged(nameof(FilamentNotes));
        }
    }

    private static bool UpdateNotes(HashSet<string> notes, IEnumerable<string?> texts, bool keep)
    {
        var before = notes.Count;
        if (!keep)
        {
            notes.Clear();
        }

        notes.UnionWith(texts.OfType<string>());
        return !keep || notes.Count != before;
    }

    private void ClearJobs()
    {
        _pictures?.Cancel();
        _pictures = null;
        Jobs.Clear();
        SetCursor(null);
    }

    private void LoadPictures(IReadOnlyList<PrintJobRowViewModel> rows, bool replace)
    {
        if (replace || _pictures is null)
        {
            _pictures?.Cancel();
            _pictures = new CancellationTokenSource();
        }

        var previous = PicturesLoading;
        var token = _pictures.Token;
        PicturesLoading = LoadPicturesAsync(replace ? Task.CompletedTask : previous, rows, token);
    }

    // From the top, after those already asked for.
    private async Task LoadPicturesAsync(Task before, IReadOnlyList<PrintJobRowViewModel> rows, CancellationToken cancellationToken)
    {
        await before;

        // Prints of the same file share a picture.
        var pictures = rows
            .Where(row => row.Job.PictureId is not null && row.PictureData.Length == 0)
            .GroupBy(row => row.Job.PictureId!.Value)
            .ToList();
        await LimitedLoads.RunAsync(pictures, LimitedLoads.Pictures, picture => LoadPictureAsync(picture.Key, picture, cancellationToken), cancellationToken);
    }

    private async Task LoadPictureAsync(Guid pictureId, IEnumerable<PrintJobRowViewModel> rows, CancellationToken cancellationToken)
    {
        // A picture never changes under its id.
        var key = $"print-picture/{pictureId}";
        try
        {
            if (!_images.TryGetBytes(key, out var data) || data is null)
            {
                data = (await _client.GetPictureAsync(pictureId, cancellationToken)).Data;
                _images.Add(key, data);
            }

            foreach (var row in rows)
            {
                row.PictureData = data;
            }
        }
        catch (OperationCanceledException)
        {
            // The list was read again or closed.
        }
        catch (NotFoundException)
        {
            // Removed by retention since the page was read: the rows keep their placeholder.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to load print picture {PictureId}", pictureId);
        }
    }

    // What is shown stays while it is read again, so the list does not jump back to its top.
    private async void HandlePrintJobChanged(object recipient, PrintJobEntityChanged message)
    {
        var change = message.Value;
        if (change.WorkspaceId != _workspaceId || !ShowsPrintsOf(change.PrinterId))
        {
            return;
        }

        // A read under way may still hold the print as it was; the read asked for below replaces it.
        _loads++;

        // A reload keeps the rows below its first page as they are, so a deleted print is taken out here.
        if (change.Kind == ChangeKind.Deleted && Jobs.FirstOrDefault(row => row.Job.Id == change.EntityId) is { } deleted)
        {
            Jobs.Remove(deleted);
        }

        await _changeReload.RequestAsync();
    }

    private async void HandlePrinterChanged(EntityChanged change)
    {
        if (_printers is null || change.WorkspaceId != _workspaceId)
        {
            return;
        }

        // The prints of a removed printer stay in the history, but no longer under its id.
        if (change.Kind == ChangeKind.Deleted && ShowsPrintsOf(change.EntityId))
        {
            _loads++;
            _ = _changeReload.RequestAsync();
        }

        await _printerReload.RequestAsync();
    }

    // A change that names no printer can be to any print.
    private bool ShowsPrintsOf(Guid? printerId) =>
        SelectedPrinter.PrinterId is not { } shown || printerId is not { } changed || changed == shown;

    private Task ReloadPrintersAsync() =>
        _workspaceId is { } workspaceId ? LoadPrintersAsync(workspaceId, CancellationToken.None) : Task.CompletedTask;
}
