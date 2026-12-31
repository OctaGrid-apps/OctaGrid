using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.ViewModels;

/// <summary>A printer in the Places view. A disabled one keeps its position and says that it is disabled.</summary>
public partial class PrinterTileViewModel : ViewModelBase
{
    public PrinterTileViewModel(Guid printerId)
    {
        PrinterId = printerId;
    }

    public Guid PrinterId { get; }

    public string ConnectorId { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Description))]
    public partial string Name { get; private set; } = string.Empty;

    /// <summary>The printer's card, which receives its telemetry; null for a disabled printer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Item), nameof(IsDisabled), nameof(HasJob), nameof(NeedsAttention), nameof(Description), nameof(Details))]
    public partial PrinterDashboardCardViewModel? Card { get; private set; }

    public PrinterStatusWidget? Item => Card?.Item;

    public bool IsDisabled => Card is null;

    /// <summary>It is printing, so there is progress to show.</summary>
    public bool HasJob => Item is { IsPrinting: true } or { IsPaused: true };

    /// <summary>The printer waits for someone: it stopped by itself, or reported an error nobody has looked at.</summary>
    public bool NeedsAttention =>
        Item is { } item
        && (item.HasUnseenError || (item.IsStateKnown && item.State is UniversalPrinterState.Error or UniversalPrinterState.Failed or UniversalPrinterState.Paused));

    /// <summary>The printer does not match the dashboard's filters.</summary>
    [ObservableProperty]
    public partial bool IsDimmed { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Details))]
    public partial bool IsCompact { get; set; }

    /// <summary>What only a comfortable tile shows; null in a compact one, so the view does not build it.</summary>
    public PrinterStatusWidget? Details => IsCompact ? null : Item;

    /// <summary>What a screen reader says for the printer.</summary>
    public string Description => Item switch
    {
        null => $"{Name}, disabled",
        { IsConnectorAvailable: false } => $"{Name}, connector unavailable",
        _ when HasJob =>
            string.Create(CultureInfo.CurrentCulture, $"{Name}, {Item.DisplayState}, {Item.Progress * 100:F0} percent"),
        _ => $"{Name}, {Item.DisplayState}",
    };

    public void Show(PrinterResponse printer, PrinterDashboardCardViewModel? card)
    {
        ConnectorId = printer.ConnectorId;
        Name = printer.Name;
        if (Card == card)
        {
            return;
        }

        Detach();
        Card = card;
        if (card is not null)
        {
            card.Item.PropertyChanged += OnItemChanged;
        }
    }

    /// <summary>Stops following the card, which lives on without this tile.</summary>
    public void Detach()
    {
        if (Card is { } card)
        {
            card.Item.PropertyChanged -= OnItemChanged;
        }
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PrinterStatusWidget.DisplayState):
            case nameof(PrinterStatusWidget.HasUnseenError):
                OnPropertyChanged(nameof(HasJob));
                OnPropertyChanged(nameof(NeedsAttention));
                OnPropertyChanged(nameof(Description));
                break;
            case nameof(PrinterStatusWidget.Progress):
            case nameof(PrinterStatusWidget.IsConnectorAvailable):
                OnPropertyChanged(nameof(Description));
                break;
        }
    }
}
