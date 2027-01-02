using System.Collections.ObjectModel;
using System.ComponentModel;
using OctaGrid.Client.Models;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

public class PrinterStatusWidget : INotifyPropertyChanged
{
    private IReadOnlyList<PrinterCondition> _reported = [];
    private readonly SeenConditions _seen;

    /// <summary>Starts with nothing seen. The XAML previewer needs it: XAML does not use optional parameters.</summary>
    public PrinterStatusWidget()
        : this(new SeenConditions())
    {
    }

    /// <param name="seen">What the user has already been shown of this printer.</param>
    public PrinterStatusWidget(SeenConditions seen)
    {
        _seen = seen;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    // Completed/Cancelled/Failed are last-job results: the printer is ready, so a new print can start.
    public bool CanStartPause => IsConnectorAvailable && State is UniversalPrinterState.Idle or UniversalPrinterState.Completed
                                   or UniversalPrinterState.Cancelled or UniversalPrinterState.Failed
                                   or UniversalPrinterState.Printing or UniversalPrinterState.Paused;

    /// <summary>True when a new print can be started: the printer is ready, not busy with a job.</summary>
    public bool CanStartNewPrint => IsConnectorAvailable && State is UniversalPrinterState.Idle or UniversalPrinterState.Completed
                                        or UniversalPrinterState.Cancelled or UniversalPrinterState.Failed;

    public bool CanStop => IsConnectorAvailable && State is UniversalPrinterState.Preparing or UniversalPrinterState.Printing
                                  or UniversalPrinterState.Paused;

    public int? CurrentLayer
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                OnPropertyChanged(nameof(CurrentLayer));
            }
        }
    }

    public Guid Id { get; set; }

    /// <summary>Id of the connector that talks to the printer; used to filter the dashboard.</summary>
    public string ConnectorId { get; set; } = string.Empty;

    /// <summary>The agent that connects to the printer, or null when none is assigned. Its connectors decide what the printer can do.</summary>
    public Guid? AgentId { get; set; }

    /// <summary>False when the connector is switched off or removed, so the printer cannot connect.</summary>
    public bool IsConnectorAvailable
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                OnPropertyChanged(nameof(IsConnectorAvailable));
                OnPropertyChanged(nameof(CanStartNewPrint));
                OnPropertyChanged(nameof(CanStartPause));
                OnPropertyChanged(nameof(CanStop));
            }
        }
    } = true;

    public bool IsPaused => State == UniversalPrinterState.Paused;

    public bool IsPrinting => State == UniversalPrinterState.Printing;

    public string Name
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                OnPropertyChanged(nameof(Name));
            }
        }
    } = string.Empty;

    public string? PrintFileName
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                OnPropertyChanged(nameof(PrintFileName));
            }
        }
    }

    /// <summary>How long the job has been printing, without its pauses; null when the printer does not report it.</summary>
    public TimeSpan? PrintTime
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                OnPropertyChanged(nameof(PrintTime));
                OnElapsedTimeChanged();
            }
        }
    }

    /// <summary>
    /// True when the printer reports how long the job has run. Some (Bambu Lab) report only the time left, and a
    /// row of zeros would read as a job that has not started.
    /// </summary>
    public bool HasReportedElapsedTime => PrintTime > TimeSpan.Zero || PrintTimeTotal > TimeSpan.Zero;

    /// <summary>
    /// How long ago the running job started, as the print history saw it start, pauses included. Set only for a
    /// printer that does not report its own elapsed time; null when the start was not seen.
    /// </summary>
    public TimeSpan? RunningFor
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                OnPropertyChanged(nameof(RunningFor));
                OnElapsedTimeChanged();
            }
        }
    }

    /// <summary>True when some elapsed time of the job is known: the printer's own, or else <see cref="RunningFor"/>.</summary>
    public bool HasElapsedTime => HasReportedElapsedTime || RunningFor is not null;

    /// <summary>The job's elapsed time to show in one figure: the printer's time spent printing, or else <see cref="RunningFor"/>.</summary>
    public TimeSpan? ElapsedTime => HasReportedElapsedTime ? PrintTime : RunningFor;

    /// <summary>True when only <see cref="RunningFor"/> is known, which the printer page shows instead of the printer's two times.</summary>
    public bool HasOnlyRunningFor => !HasReportedElapsedTime && RunningFor is not null;

    /// <summary>The printer's estimate of the time left in the current job; null when it gives none.</summary>
    public TimeSpan? RemainingTime
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                OnPropertyChanged(nameof(RemainingTime));
            }
        }
    }

    /// <summary>How long the job has run in all, pauses included; null when the printer does not report it.</summary>
    public TimeSpan? PrintTimeTotal
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                OnPropertyChanged(nameof(PrintTimeTotal));
                OnElapsedTimeChanged();
            }
        }
    }

    private void OnElapsedTimeChanged()
    {
        OnPropertyChanged(nameof(HasReportedElapsedTime));
        OnPropertyChanged(nameof(HasElapsedTime));
        OnPropertyChanged(nameof(ElapsedTime));
        OnPropertyChanged(nameof(HasOnlyRunningFor));
    }

    public double Progress
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                OnPropertyChanged(nameof(Progress));
            }
        }
    }

    public string StartPauseLabel => State switch
    {
        UniversalPrinterState.Printing => "Pause",
        UniversalPrinterState.Paused => "Resume",
        _ => "Start"
    };

    /// <summary>False until the printer has reported a state, so the default <see cref="State" /> is not mistaken for a real Offline.</summary>
    public bool IsStateKnown { get; private set; }

    /// <summary>The state to show: Connecting until the printer has reported, so the default is never shown as Offline.</summary>
    public UniversalPrinterState DisplayState => IsStateKnown ? State : UniversalPrinterState.Connecting;

    public UniversalPrinterState State
    {
        get;
        set
        {
            var firstReport = !IsStateKnown;
            IsStateKnown = true;
            if (field != value || firstReport)
            {
                field = value;
                OnPropertyChanged(nameof(State));
                OnPropertyChanged(nameof(DisplayState));
                OnPropertyChanged(nameof(IsPrinting));
                OnPropertyChanged(nameof(IsPaused));
                OnPropertyChanged(nameof(CanStartNewPrint));
                OnPropertyChanged(nameof(CanStartPause));
                OnPropertyChanged(nameof(CanStop));
                OnPropertyChanged(nameof(StartPauseLabel));
                OnPropertyChanged(nameof(NeedsAttention));
            }
        }
    }

    /// <summary>The printer waits for someone: it stopped by itself, or reported an error nobody has looked at.</summary>
    public bool NeedsAttention =>
        HasUnseenError || (IsStateKnown && State is UniversalPrinterState.Error or UniversalPrinterState.Failed or UniversalPrinterState.Paused);

    /// <summary>What the worst warning or error that the printer reports now says, seen or not; null when there is none.</summary>
    public string? Problem
    {
        get;
        private set
        {
            if (field != value)
            {
                field = value;
                OnPropertyChanged(nameof(Problem));
            }
        }
    }

    /// <summary>
    /// A snapshot brought a warning or error that the user has not been shown. Raised once per snapshot, also when
    /// <see cref="UnseenSeverity"/> stays the same.
    /// </summary>
    public event EventHandler? UnseenConditionAppeared;

    /// <summary>Takes what the latest snapshot says is wrong with the printer.</summary>
    public void SetConditions(IReadOnlyList<PrinterCondition> conditions)
    {
        var before = _reported;
        _reported = conditions;
        Problem = conditions.Where(c => c.Severity >= PrinterSeverity.Warning).MaxBy(c => c.Severity)?.Message;
        RefreshUnseen();

        if (conditions.Any(c => IsUnseen(c) && !before.Contains(c)))
        {
            UnseenConditionAppeared?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// How serious the worst condition is that appeared since the user last looked (<see cref="MarkConditionsSeen" />), or
    /// null when there is none. Information is left out: it needs no attention.
    /// </summary>
    public PrinterSeverity? UnseenSeverity
    {
        get;
        private set
        {
            if (field != value)
            {
                field = value;
                OnPropertyChanged(nameof(UnseenSeverity));
                OnPropertyChanged(nameof(HasUnseenError));
                OnPropertyChanged(nameof(HasUnseenWarning));
                OnPropertyChanged(nameof(NeedsAttention));
                OnPropertyChanged(nameof(EventsLabel));
                OnPropertyChanged(nameof(ShowEventsLabel));
            }
        }
    }

    public bool HasUnseenError => UnseenSeverity >= PrinterSeverity.Error;

    public bool HasUnseenWarning => UnseenSeverity == PrinterSeverity.Warning;

    /// <summary>The name of the events tab, which also says what its coloured dot means.</summary>
    public string EventsLabel => "Events" + UnseenHint;

    /// <summary>The name of the button that opens the events, which also says what its coloured dot means.</summary>
    public string ShowEventsLabel => "Show events" + UnseenHint;

    private string UnseenHint => UnseenSeverity switch
    {
        >= PrinterSeverity.Error => " (new error)",
        PrinterSeverity.Warning => " (new warning)",
        _ => ""
    };

    /// <summary>Call when the user was shown the printer's events: what is wrong now is no longer new.</summary>
    public void MarkConditionsSeen()
    {
        foreach (var condition in _reported)
        {
            _seen.Add(condition);
        }

        RefreshUnseen();
    }

    private void RefreshUnseen() =>
        UnseenSeverity = _reported
            .Where(IsUnseen)
            .Max(c => (PrinterSeverity?)c.Severity);

    private bool IsUnseen(PrinterCondition condition) =>
        condition.Severity >= PrinterSeverity.Warning && !_seen.Contains(condition);

    public byte[] ThumbnailData
    {
        get;
        set
        {
            field = value;
            OnPropertyChanged(nameof(ThumbnailData));
        }
    } = [];

    public int? TotalLayerCount
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                OnPropertyChanged(nameof(TotalLayerCount));
            }
        }
    }

    /// <summary>The nozzle that filament would be moved through; null when there is none or more than one.</summary>
    public MainTemperature? ActiveNozzle
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                OnPropertyChanged(nameof(ActiveNozzle));
            }
        }
    }

    /// <summary>The printer is loading, unloading or changing filament, which it can do without a job.</summary>
    public bool IsChangingFilament
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                OnPropertyChanged(nameof(IsChangingFilament));
            }
        }
    }

    /// <summary>Filament units and external holders with their slots; empty when the printer reports none.</summary>
    public IReadOnlyList<FilamentUnit> FilamentUnits { get; private set; } = [];

    public bool HasFilamentUnits => FilamentUnits.Count > 0;

    /// <summary>Keeps the list when nothing in it changed, so the page does not rebuild it on every report.</summary>
    public void ShowFilaments(IReadOnlyList<FilamentUnit> units)
    {
        if (!units.SequenceEqual(FilamentUnits))
        {
            FilamentUnits = units;
            OnPropertyChanged(nameof(FilamentUnits));
            OnPropertyChanged(nameof(HasFilamentUnits));
        }
    }

    /// <summary>
    /// The nozzles in tool order, then the bed. A printer that has not reported yet shows an empty hotend and bed, so the
    /// card keeps its shape while it loads.
    /// </summary>
    public ObservableCollection<TemperatureTileViewModel> Temperatures { get; } =
    [
        new(TemperatureSensorIds.Nozzle, SensorLabels.For(TemperatureSensorIds.Nozzle)!),
        new(TemperatureSensorIds.Bed, SensorLabels.For(TemperatureSensorIds.Bed)!),
    ];

    /// <summary>
    /// Shows the printer's temperatures as <see cref="MainTemperatures.Of" /> lists them. Each tile stays with its sensor,
    /// so a tile never shows another sensor's reading; tiles of sensors the printer no longer reports go away. A snapshot
    /// without any (one sent while the printer is offline) leaves the tiles as they are.
    /// </summary>
    public void ShowTemperatures(IReadOnlyList<MainTemperature> temperatures)
    {
        if (temperatures.Count == 0)
        {
            return;
        }

        for (var i = 0; i < temperatures.Count; i++)
        {
            var id = temperatures[i].Sensor.Id;
            var at = IndexOf(id, from: i);
            if (at < 0)
            {
                Temperatures.Insert(i, new TemperatureTileViewModel(id, temperatures[i].Label));
            }
            else if (at != i)
            {
                Temperatures.Move(at, i);
            }

            Temperatures[i].Show(temperatures[i]);
        }

        while (Temperatures.Count > temperatures.Count)
        {
            Temperatures.RemoveAt(Temperatures.Count - 1);
        }
    }

    private int IndexOf(string sensorId, int from)
    {
        for (var i = from; i < Temperatures.Count; i++)
        {
            if (Temperatures[i].SensorId == sensorId)
            {
                return i;
            }
        }

        return -1;
    }

    protected virtual void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
