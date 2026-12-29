using System.Globalization;
using System.Text.Json;
using OctaGrid.Extensions.Models;
using OctaGrid.PrintFiles;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>A loaded spool the printer can feed from.</summary>
/// <param name="TrayId">The global tray id the start command maps filaments to: AMS unit × 4 + slot.</param>
/// <param name="Type">The filament type set for the spool, such as "PLA".</param>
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
    // so their spools are not offered for matching; they are only counted, so the AMS is never turned off as if
    // there were none.
    private const int FirstHtUnitId = 128;

    // The external holders of a printer with two nozzles, by the id the report and the start command use.
    private const int LeftHolderId = 254;
    private const int RightHolderId = 255;

    private const string UnsetColor = "00000000";

    private readonly SortedDictionary<int, SortedDictionary<int, (string Type, string Color)>> _units = [];

    // Kept for the session: no report is known to say an AMS HT was detached.
    private readonly SortedDictionary<int, (string Type, string Color)?> _htUnits = [];
    private (string Type, string Color)? _external;

    // The last tray_exist_bits: a tray can hold a spool whose filament type was never set.
    private ulong _trayBits;

    // By holder id. Used once a report has listed several holders.
    private readonly SortedDictionary<int, (string Type, string Color)> _holders = [];

    // The nozzle each AMS unit feeds. A unit that is not connected to one is left out.
    private readonly Dictionary<int, int> _nozzleOfUnit = [];
    private bool _severalHolders;
    private bool _holdersKnown;
    private bool _known;

    /// <summary>What is loaded now.</summary>
    public BambuLoadedFilaments Loaded { get; private set; } = BambuLoadedFilaments.None;

    /// <summary>Applies the "print" object of a report.</summary>
    public void Apply(JsonElement print)
    {
        var changed = false;
        if (print.TryGetProperty("ams", out var ams) && ams.ValueKind == JsonValueKind.Object)
        {
            if (ams.TryGetProperty("ams", out var units) && units.ValueKind == JsonValueKind.Array)
            {
                changed |= !_known;
                _known = true;
                foreach (var unit in units.EnumerateArray())
                {
                    changed |= ApplyUnit(unit);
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
                    _nozzleOfUnit.Remove(unitId);
                }
            }

            if (TryGetBits(ams, "tray_exist_bits", out var trayBits))
            {
                _trayBits = trayBits;
                foreach (var (unitId, slots) in _units.Where(u => u.Key < 16))
                {
                    foreach (var slot in slots.Keys.Where(s => (trayBits & (1UL << (unitId * 4 + s))) == 0).ToList())
                    {
                        changed |= slots.Remove(slot);
                    }
                }
            }
        }

        if (print.TryGetProperty("vt_tray", out var external) && external.ValueKind == JsonValueKind.Object)
        {
            changed |= !_holdersKnown;
            _holdersKnown = true;
            if (TryReadSpool(external, out var spool))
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
                && TryReadSpool(holders[0], out var held))
            {
                _external = held;
                changed = true;
            }
        }

        if (changed)
        {
            Loaded = Snapshot();
        }
    }

    /// <summary>Every slot of every unit and external holder, the empty ones included, for the telemetry.</summary>
    public IReadOnlyList<FilamentUnit> Units()
    {
        var units = new List<FilamentUnit>();
        foreach (var (unitId, slots) in _units)
        {
            var side = _severalHolders && _nozzleOfUnit.TryGetValue(unitId, out var nozzle)
                ? nozzle == 0 ? " (right nozzle)" : " (left nozzle)"
                : string.Empty;
            units.Add(new FilamentUnit(
                $"AMS {Letter(unitId)}{side}",
                [.. Enumerable.Range(0, 4).Select(s => Slot(
                    s + 1,
                    slots.TryGetValue(s, out var spool) ? spool : null,
                    unitId < 16 && (_trayBits & (1UL << (unitId * 4 + s))) != 0))]));
        }

        units.AddRange(_htUnits.Select(u => new FilamentUnit($"AMS HT {Letter(u.Key - FirstHtUnitId)}", [Slot(1, u.Value)])));

        if (_severalHolders)
        {
            units.Add(Holder("External spool (left)", LeftHolderId));
            units.Add(Holder("External spool (right)", RightHolderId));
        }
        else if (_holdersKnown)
        {
            units.Add(new FilamentUnit("External spool", [Slot(1, _external)]));
        }

        return units;

        FilamentUnit Holder(string name, int id) =>
            new(name, [Slot(1, _holders.TryGetValue(id, out var spool) ? spool : null)]);

        static string Letter(int index) =>
            index is >= 0 and < 26 ? ((char)('A' + index)).ToString() : index.ToString(CultureInfo.InvariantCulture);

        static FilamentSlot Slot(int number, (string Type, string Color)? spool, bool present = false) =>
            new(number, spool is not null || present)
            {
                Type = spool?.Type,
                Color = spool?.Color is { Length: > 0 } color ? color : null,
            };
    }

    private bool ApplyHolder(JsonElement holder)
    {
        if (holder.ValueKind != JsonValueKind.Object || !TryGetInt(holder, "id", out var id) || id is not (LeftHolderId or RightHolderId)
            || !TryReadSpool(holder, out var spool))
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

    private bool ApplyUnit(JsonElement unit)
    {
        if (unit.ValueKind != JsonValueKind.Object || !TryGetInt(unit, "id", out var unitId) || unitId < 0)
        {
            return false;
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

            if (TryReadSpool(tray, out var spool))
            {
                if (spool is { } loaded)
                {
                    slots[slot] = loaded;
                }
                else
                {
                    slots.Remove(slot);
                }
            }
            else if (tray.EnumerateObject().Count() == 1)
            {
                // A tray with nothing but its id is an empty slot.
                slots.Remove(slot);
            }
        }

        return true;
    }

    // An HT unit has one slot, which follows the same rules as a tray of a four-slot unit.
    private bool ApplyHtUnit(JsonElement unit, int unitId)
    {
        var added = _htUnits.TryAdd(unitId, null);
        if (unit.TryGetProperty("tray", out var trays) && trays.ValueKind == JsonValueKind.Array)
        {
            foreach (var tray in trays.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.Object))
            {
                if (TryReadSpool(tray, out var spool))
                {
                    _htUnits[unitId] = spool;
                }
                else if (tray.EnumerateObject().Count() == 1)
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

    // True when the tray says what it holds: a spool, or null for none (an empty type).
    private static bool TryReadSpool(JsonElement tray, out (string Type, string Color)? spool)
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
        spool = (type, color ?? string.Empty);
        return true;
    }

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
