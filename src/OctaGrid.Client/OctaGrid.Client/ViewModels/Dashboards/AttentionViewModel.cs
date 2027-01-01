using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// The printers that wait for someone, in one strip. The dashboard's filters do not apply to it, so a search cannot hide
/// a printer that stopped. A user who sees all printers at once can hide the strip; a button at the top of the page then
/// counts and lists them.
/// </summary>
public partial class AttentionViewModel : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly IAppSettingsStore _settings;

    public AttentionViewModel(IAppSettingsStore settings, ILogger logger)
    {
        _settings = settings;
        _logger = logger;
        IsHidden = settings.ClientSettings.IsAttentionPanelHidden;
    }

    /// <summary>All printers that wait, the most serious first.</summary>
    public ObservableCollection<AttentionItemViewModel> Items { get; } = [];

    /// <summary>The first of them, as many as fit in the strip.</summary>
    public ObservableCollection<AttentionItemViewModel> Shown { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(HasMore), nameof(ShowAllLabel))]
    public partial int Count { get; private set; }

    /// <summary>The user hid the strip; remembered on this device.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStripVisible))]
    public partial bool IsHidden { get; private set; }

    public bool IsStripVisible => IsShown && !IsHidden;

    /// <summary>
    /// The strip has something to show, or had. It stays after the last printer left it, until <see cref="Settle"/>: if it went away by
    /// itself, the printers would move, and a click meant for one could stop another.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStripVisible))]
    public partial bool IsShown { get; private set; }

    public string Title => Count == 0 ? "Nothing needs attention" : $"Needs attention ({Count})";

    /// <summary>How many printers fit in the strip; the view sets it when its width changes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMore))]
    public partial int Capacity { get; set; } = 1;

    public bool HasMore => Count > Capacity;

    public string ShowAllLabel => $"Show all {Count}";

    /// <param name="cards">The cards of all enabled printers.</param>
    /// <param name="addresses">Where each printer that is in a place stands.</param>
    internal void Update(IEnumerable<PrinterDashboardCardViewModel> cards, IReadOnlyDictionary<Guid, string> addresses)
    {
        var known = Items.ToDictionary(i => i.Card);
        var items = cards
            .Where(c => c.Item.NeedsAttention)
            .Select(c => known.GetValueOrDefault(c) ?? new AttentionItemViewModel(c))
            .OrderBy(i => i.Rank)
            .ThenBy(i => i.Item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var changed = new HashSet<AttentionItemViewModel>();
        foreach (var item in items)
        {
            if (item.Show(addresses.GetValueOrDefault(item.Item.Id)))
            {
                changed.Add(item);
            }
        }

        Count = items.Count;
        IsShown |= Count > 0;
        Synchronize(Items, items, changed);
        ShowItems(changed);
    }

    /// <summary>Takes an empty strip off the page. Call when what the page shows changes anyway.</summary>
    internal void Settle() => IsShown = Count > 0;

    [RelayCommand]
    private void HideStrip() => SetHidden(true);

    [RelayCommand]
    private void ShowStrip()
    {
        // Also when nothing needs attention: the user asked for it.
        IsShown = true;
        SetHidden(false);
    }

    private void SetHidden(bool value)
    {
        IsHidden = value;
        _settings.StartUpdate(s => s with { IsAttentionPanelHidden = value }, _logger);
    }

    partial void OnCapacityChanged(int value) => ShowItems([]);

    private void ShowItems(HashSet<AttentionItemViewModel> changed) => Synchronize(Shown, Items.Take(Capacity).ToList(), changed);

    // A button whose item is moved is built again and loses the keyboard focus, so only an item whose own place in the
    // order changed is taken out and put back; the others keep theirs relative to each other.
    private static void Synchronize(
        ObservableCollection<AttentionItemViewModel> list, List<AttentionItemViewModel> target, HashSet<AttentionItemViewModel> changed)
    {
        foreach (var gone in list.Except(target).ToList())
        {
            list.Remove(gone);
        }

        if (!list.SequenceEqual(target.Where(list.Contains)))
        {
            foreach (var item in list.Where(changed.Contains).ToList())
            {
                list.Remove(item);
            }
        }

        for (var i = 0; i < target.Count; i++)
        {
            var at = list.IndexOf(target[i]);
            if (at < 0)
            {
                list.Insert(i, target[i]);
            }
            else if (at != i)
            {
                // Two printers with the same name and rank, which the server now lists the other way round.
                list.Move(at, i);
            }
        }
    }
}
