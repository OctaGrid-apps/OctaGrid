namespace OctaGrid.Connectors.BambuLab;

/// <summary>What the printer has set for the filament in an AMS tray or on an external holder.</summary>
/// <param name="Type">The type, such as "PLA"; empty when none is set.</param>
/// <param name="Color">The colour as six upper-case hex digits (RRGGBB), or empty when none is set.</param>
internal sealed record BambuFilament(string Type, string Color)
{
    /// <summary>A spool whose filament is not set.</summary>
    public static BambuFilament Unset { get; } = new(string.Empty, string.Empty);

    /// <summary>The profile the printer knows the filament by (<c>tray_info_idx</c>); empty when none is set.</summary>
    public string Code { get; init; } = string.Empty;

    public int MinTemperature { get; init; }

    public int MaxTemperature { get; init; }

    /// <summary>Whether the printer read the filament from the spool's RFID tag, which it does not let anyone change.</summary>
    public bool HasTag { get; init; }
}

/// <summary>A place whose filament can be set, as the commands address it.</summary>
/// <param name="AmsId">The AMS unit, or the external holder.</param>
/// <param name="SlotId">The slot within the unit; 0 for a holder.</param>
/// <param name="Filament">What is set now; null for a holder without a filament.</param>
internal sealed record BambuSlot(int AmsId, int SlotId, BambuFilament? Filament)
{
    private const int LeftHolderId = 254;

    public bool IsHolder => AmsId >= LeftHolderId;

    /// <summary>The <c>tray_id</c> of <c>ams_filament_setting</c>. Bambu Studio sends the same one for every holder.</summary>
    public int TrayId => IsHolder ? LeftHolderId : SlotId;

    /// <summary>The <c>tray_id</c> of <c>extrusion_cali_sel</c>, which counts the slots of all units.</summary>
    public int CalibrationTrayId => IsHolder ? AmsId : AmsId * 4 + SlotId;
}

/// <summary>A generic filament of Bambu Studio's, which every printer knows by its code.</summary>
internal sealed record BambuFilamentPreset(string Type, string Code, int MinTemperature, int MaxTemperature)
{
    private const string FlexibleType = "TPU";

    public static IReadOnlyList<BambuFilamentPreset> All { get; } =
    [
        new("PLA", "GFL99", 190, 240),
        new("PETG", "GFG99", 220, 270),
        new("ABS", "GFB99", 240, 280),
        new("ASA", "GFB98", 240, 280),
        new(FlexibleType, "GFU99", 200, 250),
        new("TPU-AMS", "GFU98", 200, 250),
        new("PC", "GFC99", 260, 290),
        new("PA", "GFN99", 240, 280),
        new("PA-CF", "GFN98", 260, 300),
        new("PLA-CF", "GFL98", 190, 240),
        new("PETG-CF", "GFG98", 240, 270),
        new("HIPS", "GFS98", 220, 270),
    ];

    /// <summary>Whether an AMS can feed it: ordinary TPU is too soft and jams there.</summary>
    public bool FitsAms => Type != FlexibleType;
}
