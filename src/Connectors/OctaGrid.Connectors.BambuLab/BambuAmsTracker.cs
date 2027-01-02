using System.Globalization;
using System.Text.Json;
using OctaGrid.Extensions.Models;
using OctaGrid.PrintFiles;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>A loaded spool the printer can feed from.</summary>
/// <param name="TrayId">The global tray id the start command maps filaments to: AMS unit × 4 + slot.</param>
/// <param name="Type">The filament type set for the spool, such as "PLA"; empty for an AMS tray without one.</param>
/// <param name="Color">The colour as six upper-case hex digits (RRGGBB), or empty when none is set.</param>
internal sealed record BambuTray(int TrayId, string Type, string Color)
{
    /// <summary>
    /// The nozzle the spool feeds on a printer with two, where 0 is the right one and 1 the left. Null on a printer
    /// with one, and for an AMS that is not connected to a nozzle.
    /// </summary>
    public int? Nozzle { get; init; }
}

/// <summary>What the printer has loaded, as its last reports said.</summary>
/// <param name="AmsTrays">The loaded AMS trays, by tray id.</param>
/// <param name="ExternalSpool">The spool on the external holder, when its type is set.</param>
internal sealed record BambuLoadedFilaments(IReadOnlyList<BambuTray> AmsTrays, BambuTray? ExternalSpool)
{
    /// <summary>Nothing reported yet.</summary>
    public static BambuLoadedFilaments None { get; } = new([], null);

    /// <summary>Whether any AMS unit is attached, an AMS HT included.</summary>
    public bool HasAms { get; init; }

    /// <summary>
    /// Whether an AMS HT is attached. Its spools are not in <see cref="AmsTrays"/>, because how the start command
    /// addresses them is not known yet.
    /// </summary>
    public bool HasAmsHt { get; init; }

    /// <summary>
    /// Whether the printer has an external holder per nozzle, as the H2D. Their spools are in
    /// <see cref="NozzleSpools"/>, not in <see cref="ExternalSpool"/>.
    /// </summary>
    public bool HasSeveralExternalHolders { get; init; }

    /// <summary>
    /// Whether a report has listed the external holders yet. Until then a printer with two nozzles cannot be told
    /// apart from one with a single nozzle.
    /// </summary>
    public bool HoldersKnown { get; init; }

    /// <summary>The spools on the external holders of a printer with one per nozzle, when their types are set.</summary>
    public IReadOnlyList<BambuTray> NozzleSpools { get; init; } = [];

    /// <summary>
    /// Whether a report has described the AMS yet. Until then the AMS cannot be told apart from no AMS, so nothing
    /// should start.
    /// </summary>
    public bool Known { get; init; }

    /// <summary>Whether the spool is on an external holder, not in an AMS.</summary>
    public bool IsExternal(BambuTray spool) => spool == ExternalSpool || NozzleSpools.Contains(spool);

    /// <summary>What telemetry and the start dialog name the spool by.</summary>
    public string SpoolId(BambuTray spool) =>
        string.Create(CultureInfo.InvariantCulture, $"{(IsExternal(spool) ? "holder" : "ams")}:{spool.TrayId}");

    /// <summary>Every loaded spool, the AMS trays first.</summary>
    public IEnumerable<BambuTray> All() =>
        ExternalSpool is { } external ? AmsTrays.Append(external) : AmsTrays.Concat(NozzleSpools);

    /// <summary>The spools as telemetry lists them; null while the reports have not described them.</summary>
    public IReadOnlyList<PrinterSpool>? ToSpools() =>
        !Known ? null
        : [.. All().Select(s => new PrinterSpool(SpoolId(s), s.Type, s.Color.Length > 0 ? s.Color : null)
        {
            Label = BambuFilamentMatcher.Label(s, this),
            IsExternal = IsExternal(s),
            ToolIds = !HasSeveralExternalHolders ? null : s.Nozzle is { } nozzle ? [BambuExtruders.ToolId(nozzle)] : [],
        })];

    /// <summary>Whether <paramref name="other"/> says the same, comparing the spools by value.</summary>
    public bool SameAs(BambuLoadedFilaments other) =>
        this with { AmsTrays = other.AmsTrays, NozzleSpools = other.NozzleSpools } == other
        && AmsTrays.SequenceEqual(other.AmsTrays)
        && NozzleSpools.SequenceEqual(other.NozzleSpools);
}

/// <summary>
/// Follows the AMS and external spool through the printer's reports. A full report lists every unit and tray; later
/// reports may carry only the trays that changed, so a tray keeps its spool until a report empties it or the
/// existence bits say it is gone.
/// </summary>
internal sealed class BambuAmsTracker
{
    // Marks the external spool of a printer with one nozzle among the loaded spools. It is not sent:
    // ProjectFileOptions decides how the start command names that spool.
    private const int ExternalTrayId = 254;

    // AMS HT units report ids from 128 with one slot each. How the start command addresses them is not known yet,
    // so their spools are shown but not offered for matching; the units are counted, so the AMS is never turned off
    // as if there were none.
    private const int FirstHtUnitId = 128;

    // The external holders of a printer with two nozzles, by the id the report and the start command use.
    private const int LeftHolderId = 254;
    private const int RightHolderId = 255;

    // Units with four slots. How the filament of any other unit is set is not known.
    private const int MaxEditableUnits = 4;

    private const string UnsetColor = "00000000";

    private readonly SortedDictionary<int, SortedDictionary<int, BambuFilament>> _units = [];

    // Kept for the session: no report is known to say an AMS HT was detached.
    private readonly SortedDictionary<int, BambuFilament?> _htUnits = [];
    private BambuFilament? _external;

    // HT units hidden from display since a report listed no unit. They remain in _htUnits, so that HasAms and
    // HasAmsHt, and with them the print start, are unaffected.
    private readonly HashSet<int> _hiddenHtUnits = [];

    // Tray existence bits, for display only: a newly inserted spool sets its bit before the printer reports its
    // filament type.
    private ulong _occupied;

    private readonly Dictionary<int, int> _humidityOfUnit = [];

    // The filament source of each nozzle ("snow"), encoded as AMS id × 256 + slot. Printers without per-nozzle
    // reporting send a single global tray id ("tray_now").
    private readonly Dictionary<int, int> _slotInNozzle = [];
    private int? _currentTray;

    // By holder id. Used once a report has listed several holders.
    private readonly SortedDictionary<int, BambuFilament> _holders = [];

    // The nozzle each AMS unit feeds. A unit that is not connected to one is left out.
    private readonly Dictionary<int, int> _nozzleOfUnit = [];
    private bool _severalHolders;
    private bool _holdersKnown;
    private bool _known;

    /// <summary>What is loaded now.</summary>
    public BambuLoadedFilaments Loaded { get; private set; } = BambuLoadedFilaments.None;

    /// <summary>
    /// Applies the "print" object of a report. Returns true if what is loaded changed; full reports repeat every spool.
    /// </summary>
    public bool Apply(JsonElement print)
    {
        var changed = false;
        if (print.TryGetProperty("ams", out var ams) && ams.ValueKind == JsonValueKind.Object)
        {
            var hasTrayBits = TryGetBits(ams, "tray_exist_bits", out var trayBits);
            if (hasTrayBits)
            {
                _occupied = trayBits;
            }

            if (TryGetInt(ams, "tray_now", out var current))
            {
                _currentTray = current;
            }

            if (ams.TryGetProperty("ams", out var units) && units.ValueKind == JsonValueKind.Array)
            {
                changed |= !_known;
                _known = true;
                foreach (var unit in units.EnumerateArray())
                {
                    changed |= ApplyUnit(unit, trayBits);
                }

                if (units.GetArrayLength() == 0 && TryGetBits(ams, "ams_exist_bits", out var present) && present == 0)
                {
                    _hiddenHtUnits.UnionWith(_htUnits.Keys);
                    foreach (var unitId in _htUnits.Keys)
                    {
                        _humidityOfUnit.Remove(unitId);
                    }
                }
            }

            if (TryGetBits(ams, "ams_exist_bits", out var unitBits))
            {
                // No unit at all also describes the AMS, for printers that then leave the unit list out. Any other
                // value does not: the units' trays are still to come.
                if (unitBits == 0)
                {
                    changed |= !_known;
                    _known = true;
                }

                foreach (var unitId in _units.Keys.Where(id => id < 64 && (unitBits & (1UL << id)) == 0).ToList())
                {
                    changed |= _units.Remove(unitId);
                    _humidityOfUnit.Remove(unitId);
                    _nozzleOfUnit.Remove(unitId);
                }
            }

            if (hasTrayBits)
            {
                foreach (var (unitId, slots) in _units.Where(u => u.Key < 16))
                {
                    foreach (var slot in slots.Keys.Where(s => (trayBits & (1UL << (unitId * 4 + s))) == 0).ToList())
                    {
                        changed |= slots.Remove(slot);
                    }
                }
            }
        }

        ApplyNozzleSlots(print);

        if (print.TryGetProperty("vt_tray", out var external) && external.ValueKind == JsonValueKind.Object)
        {
            changed |= !_holdersKnown;
            _holdersKnown = true;
            if (TryReadSpool(external, _external, out var spool))
            {
                _external = spool;
                changed = true;
            }
        }

        // The P2S and the H2 models report the external holder only here. A printer that listed several holders
        // still has them when a later report lists one: it may be the only one that changed.
        if (print.TryGetProperty("vir_slot", out var holders) && holders.ValueKind == JsonValueKind.Array)
        {
            changed |= !_holdersKnown;
            _holdersKnown = true;
            if (holders.GetArrayLength() > 1 && !_severalHolders)
            {
                _severalHolders = true;
                changed = true;
            }

            foreach (var holder in holders.EnumerateArray())
            {
                changed |= ApplyHolder(holder);
            }

            if (holders.GetArrayLength() == 1 && holders[0].ValueKind == JsonValueKind.Object
                && TryReadSpool(holders[0], _external, out var held))
            {
                _external = held;
                changed = true;
            }
        }

        if (!changed)
        {
            return false;
        }

        var next = Snapshot();
        if (next.SameAs(Loaded))
        {
            return false;
        }

        Loaded = next;
        return true;
    }

    /// <summary>The slots whose filament can be set, by <see cref="FilamentSlot.Id"/>.</summary>
    public IReadOnlyDictionary<string, BambuSlot> Editable()
    {
        var slots = new Dictionary<string, BambuSlot>();
        foreach (var (unitId, spools) in _units.Where(u => u.Key < MaxEditableUnits))
        {
            foreach (var (slot, filament) in spools.Where(s => !s.Value.HasTag))
            {
                slots[AmsSlotId(unitId, slot)] = new BambuSlot(unitId, slot, filament);
            }
        }

        // A holder cannot sense a spool, so it can be set while it seems empty.
        if (_severalHolders)
        {
            slots[HolderSlotId(LeftHolderId)] = new BambuSlot(LeftHolderId, 0, _holders.GetValueOrDefault(LeftHolderId));
            slots[HolderSlotId(RightHolderId)] = new BambuSlot(RightHolderId, 0, _holders.GetValueOrDefault(RightHolderId));
        }
        else if (_holdersKnown)
        {
            // Bambu Studio addresses the only holder as the right one, whatever id the report gives it.
            slots[HolderSlotId(ExternalTrayId)] = new BambuSlot(RightHolderId, 0, _external);
        }

        return slots;
    }

    /// <summary>Every slot of every unit and external holder, the empty ones included, for the telemetry.</summary>
    public IReadOnlyList<FilamentUnit> Units()
    {
        var units = new List<FilamentUnit>();
        var editable = Editable();
        foreach (var (unitId, slots) in _units)
        {
            var side = _severalHolders && _nozzleOfUnit.TryGetValue(unitId, out var nozzle)
                ? nozzle == 0 ? " (right nozzle)" : " (left nozzle)"
                : string.Empty;
            units.Add(new FilamentUnit(
                $"AMS {Letter(unitId)}{side}",
                [.. Enumerable.Range(0, 4).Select(s => Slot(s + 1, AmsSlotId(unitId, s), Spool(s), IsInNozzle(unitId, s)))])
            {
                Humidity = Humidity(unitId),
            });

            BambuFilament? Spool(int slot) =>
                slots.TryGetValue(slot, out var spool) ? spool
                : unitId < 16 && (_occupied & (1UL << (unitId * 4 + slot))) != 0 ? BambuFilament.Unset
                : null;
        }

        units.AddRange(_htUnits.Where(u => !_hiddenHtUnits.Contains(u.Key)).Select(u =>
            new FilamentUnit($"AMS HT {Letter(u.Key - FirstHtUnitId)}", [Slot(1, null, u.Value, IsInNozzle(u.Key, 0))])
            {
                Humidity = Humidity(u.Key),
            }));

        if (_severalHolders)
        {
            units.Add(Holder("External spool (left)", LeftHolderId));
            units.Add(Holder("External spool (right)", RightHolderId));
        }
        else if (_holdersKnown)
        {
            var inNozzle = IsInNozzle(LeftHolderId, 0) || IsInNozzle(RightHolderId, 0);
            units.Add(new FilamentUnit("External spool", [Slot(1, HolderSlotId(ExternalTrayId), Held(_external, inNozzle), inNozzle)]));
        }

        return units;

        FilamentUnit Holder(string name, int id)
        {
            var inNozzle = IsInNozzle(id, 0);
            return new FilamentUnit(name, [Slot(1, HolderSlotId(id), Held(_holders.GetValueOrDefault(id), inNozzle), inNozzle)]);
        }

        // A holder cannot sense a spool, so one without a type counts as empty unless it feeds a nozzle.
        static BambuFilament? Held(BambuFilament? spool, bool inNozzle) =>
            spool ?? (inNozzle ? BambuFilament.Unset : null);

        int? Humidity(int unitId) => _humidityOfUnit.TryGetValue(unitId, out var humidity) ? humidity : null;

        static string Letter(int index) =>
            index is >= 0 and < 26 ? ((char)('A' + index)).ToString() : index.ToString(CultureInfo.InvariantCulture);

        FilamentSlot Slot(int number, string? id, BambuFilament? spool, bool isLoaded) =>
            new(number, spool is not null)
            {
                Id = id is not null && editable.ContainsKey(id) ? id : null,
                IsLoaded = spool is not null && isLoaded,
                Type = spool?.Type is { Length: > 0 } type ? type : null,
                Color = spool?.Color is { Length: > 0 } color ? color : null,
            };
    }

    // The same ids as BambuLoadedFilaments.SpoolId gives the spools.
    private static string AmsSlotId(int unitId, int slot) => string.Create(CultureInfo.InvariantCulture, $"ams:{unitId * 4 + slot}");

    private static string HolderSlotId(int id) => string.Create(CultureInfo.InvariantCulture, $"holder:{id}");

    private bool IsInNozzle(int amsId, int slot)
    {
        if (_slotInNozzle.Count > 0)
        {
            return _slotInNozzle.ContainsValue((amsId << 8) | slot);
        }

        return _currentTray switch
        {
            null or 255 => false,
            254 => amsId is LeftHolderId or RightHolderId,
            >= FirstHtUnitId => amsId == _currentTray && slot == 0,
            var tray => amsId == tray / 4 && slot == tray % 4,
        };
    }

    // An empty nozzle reports slot 255, which matches no slot.
    private void ApplyNozzleSlots(JsonElement print)
    {
        if (!print.TryGetProperty("device", out var device) || device.ValueKind != JsonValueKind.Object
            || !device.TryGetProperty("extruder", out var extruder) || extruder.ValueKind != JsonValueKind.Object
            || !extruder.TryGetProperty("info", out var nozzles) || nozzles.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var nozzle in nozzles.EnumerateArray())
        {
            if (nozzle.ValueKind == JsonValueKind.Object && TryGetInt(nozzle, "id", out var id) && id is 0 or 1
                && TryGetInt(nozzle, "snow", out var slot) && !IsPassing(nozzle, slot))
            {
                _slotInNozzle[id] = slot;
            }
        }
    }

    // While a spool is put in or taken out, "snow" has been recorded naming that spool's slot for a second, with the
    // previous ("spre") and target ("star") slots unchanged.
    private static bool IsPassing(JsonElement nozzle, int slot) =>
        TryGetInt(nozzle, "spre", out var previous) && TryGetInt(nozzle, "star", out var target)
        && slot != previous && slot != target;

    private bool ApplyHolder(JsonElement holder)
    {
        if (holder.ValueKind != JsonValueKind.Object || !TryGetInt(holder, "id", out var id) || id is not (LeftHolderId or RightHolderId)
            || !TryReadSpool(holder, _holders.GetValueOrDefault(id), out var spool))
        {
            return false;
        }

        if (spool is { } loaded)
        {
            _holders[id] = loaded;
            return true;
        }

        return _holders.Remove(id);
    }

    // Bambu Studio reads the nozzle from bits 8 to 11 of the unit's info. Any value but a nozzle's means the unit is
    // not connected to one.
    private void ApplyNozzle(JsonElement unit, int unitId)
    {
        if (!TryGetBits(unit, "info", out var info))
        {
            return;
        }

        if ((int)((info >> 8) & 0xF) is var nozzle and (0 or 1))
        {
            _nozzleOfUnit[unitId] = nozzle;
        }
        else
        {
            _nozzleOfUnit.Remove(unitId);
        }
    }

    private bool ApplyUnit(JsonElement unit, ulong trayBits)
    {
        if (unit.ValueKind != JsonValueKind.Object || !TryGetInt(unit, "id", out var unitId) || unitId < 0)
        {
            return false;
        }

        // "humidity_raw" is the relative humidity in percent; "humidity" is only a level from 1 to 5.
        if (TryGetInt(unit, "humidity_raw", out var humidity) && humidity is > 0 and <= 100)
        {
            _humidityOfUnit[unitId] = humidity;
        }

        if (unitId >= FirstHtUnitId)
        {
            return ApplyHtUnit(unit, unitId);
        }

        if (!_units.TryGetValue(unitId, out var slots))
        {
            slots = [];
            _units[unitId] = slots;
        }

        ApplyNozzle(unit, unitId);

        if (!unit.TryGetProperty("tray", out var trays) || trays.ValueKind != JsonValueKind.Array)
        {
            return true;
        }

        foreach (var tray in trays.EnumerateArray())
        {
            if (tray.ValueKind != JsonValueKind.Object || !TryGetInt(tray, "id", out var slot) || slot is < 0 or > 3)
            {
                continue;
            }

            if (TryReadSpool(tray, slots.GetValueOrDefault(slot), out var spool))
            {
                if (spool is { } loaded)
                {
                    slots[slot] = loaded;
                }
                else if (unitId < 16 && (trayBits & (1UL << (unitId * 4 + slot))) != 0)
                {
                    // The same report says that a spool is there, so only its type is not set. Any colour is a leftover.
                    slots[slot] = BambuFilament.Unset with { HasTag = HasTag(tray) == true };
                }
                else
                {
                    Vacate(unitId, slots, slot);
                }
            }
            else if (tray.EnumerateObject().Count() == 1)
            {
                // A tray with nothing but its id is an empty slot.
                Vacate(unitId, slots, slot);
            }
        }

        return true;
    }

    private void Vacate(int unitId, SortedDictionary<int, BambuFilament> slots, int slot)
    {
        slots.Remove(slot);
        if (unitId < 16)
        {
            _occupied &= ~(1UL << (unitId * 4 + slot));
        }
    }

    // An HT unit has one slot. No existence bit is known for it, so its tray alone says when it was emptied.
    private bool ApplyHtUnit(JsonElement unit, int unitId)
    {
        var added = _htUnits.TryAdd(unitId, null);
        _hiddenHtUnits.Remove(unitId);
        if (unit.TryGetProperty("tray", out var trays) && trays.ValueKind == JsonValueKind.Array)
        {
            foreach (var tray in trays.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.Object))
            {
                if (TryReadSpool(tray, _htUnits[unitId], out var spool))
                {
                    _htUnits[unitId] = spool ?? (HoldsSpool(tray) ? BambuFilament.Unset : null);
                }
                else if (tray.EnumerateObject().Count() == 1 || IsEmptyState(tray))
                {
                    _htUnits[unitId] = null;
                }
            }
        }

        // The loaded spools leave HT units out, so only a new unit changes them.
        return added;
    }

    private BambuLoadedFilaments Snapshot()
    {
        var trays = _units
            .SelectMany(u => u.Value.Select(s => new BambuTray(u.Key * 4 + s.Key, s.Value.Type, s.Value.Color)
            {
                Nozzle = _severalHolders && _nozzleOfUnit.TryGetValue(u.Key, out var nozzle) ? nozzle : null,
            }))
            .ToList();
        var external = !_severalHolders && _external is { } spool ? new BambuTray(ExternalTrayId, spool.Type, spool.Color) : null;
        return new BambuLoadedFilaments(trays, external)
        {
            HasAms = _units.Count > 0 || _htUnits.Count > 0,
            HasAmsHt = _htUnits.Count > 0,
            HasSeveralExternalHolders = _severalHolders,
            HoldersKnown = _holdersKnown,
            NozzleSpools = _severalHolders
                ? [.. _holders.Select(h => new BambuTray(h.Key, h.Value.Type, h.Value.Color) { Nozzle = h.Key == LeftHolderId ? 1 : 0 })]
                : [],
            Known = _known,
        };
    }

    // Without a type, AMS trays have been recorded in state 0 when empty and 10 after their spool was taken out.
    private static bool IsEmptyState(JsonElement tray) => TryGetInt(tray, "state", out var state) && state is 0 or 10;

    // AMS trays have been recorded in state 11 with a spool loaded and 27 after its type was cleared.
    private static bool HoldsSpool(JsonElement tray) => TryGetInt(tray, "state", out var state) && state is 11 or 27;

    // True when the tray says what it holds: a spool, or null for none (an empty type).
    // What the report leaves out stays as in "previous" while the type is the same.
    private static bool TryReadSpool(JsonElement tray, BambuFilament? previous, out BambuFilament? spool)
    {
        spool = null;
        if (!tray.TryGetProperty("tray_type", out var typeElement) || typeElement.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var type = typeElement.GetString()?.Trim();
        if (string.IsNullOrEmpty(type))
        {
            return true;
        }

        // 00000000 is what a holder reports when no colour was set for its spool.
        var color = tray.TryGetProperty("tray_color", out var colorElement) && colorElement.ValueKind == JsonValueKind.String
            && colorElement.GetString() != UnsetColor
            ? HexColor.Normalize(colorElement.GetString())
            : null;
        var known = previous?.Type == type ? previous : BambuFilament.Unset;
        spool = new BambuFilament(type, color ?? string.Empty)
        {
            Code = Text(tray, "tray_info_idx") ?? known.Code,
            MinTemperature = TryGetInt(tray, "nozzle_temp_min", out var min) ? min : known.MinTemperature,
            MaxTemperature = TryGetInt(tray, "nozzle_temp_max", out var max) ? max : known.MaxTemperature,
            HasTag = HasTag(tray) ?? known.HasTag,
        };
        return true;
    }

    // A spool without an RFID tag reports both ids as zeros. Null when the report has neither.
    private static bool? HasTag(JsonElement tray) =>
        (Text(tray, "tag_uid") ?? Text(tray, "tray_uuid")) is null
            ? null
            : IsTag(Text(tray, "tag_uid")) || IsTag(Text(tray, "tray_uuid"));

    private static bool IsTag(string? id) => id?.AsSpan().ContainsAnyExcept('0') == true;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    private static bool TryGetInt(JsonElement element, string name, out int value)
    {
        value = 0;
        if (!element.TryGetProperty(name, out var property))
        {
            return false;
        }

        return property.ValueKind switch
        {
            JsonValueKind.Number => property.TryGetInt32(out value),
            JsonValueKind.String => int.TryParse(property.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            _ => false,
        };
    }

    private static bool TryGetBits(JsonElement element, string name, out ulong bits)
    {
        bits = 0;
        return element.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.String
            && ulong.TryParse(property.GetString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bits);
    }
}
