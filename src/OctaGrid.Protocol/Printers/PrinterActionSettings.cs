namespace OctaGrid.Protocol.Printers;

/// <summary>What users set about one printer's actions, which its agent applies when it lists or runs them.</summary>
public sealed record PrinterActionSettings
{
    /// <summary>The actions users wrote for the printer, in their order.</summary>
    public IReadOnlyList<UserPrinterAction> UserActions { get; init; } = [];

    /// <summary>What users changed about the printer's other actions, one entry per action.</summary>
    public IReadOnlyList<PrinterActionOverride> Overrides { get; init; } = [];

    /// <summary>
    /// Action ids in the order users put them. Listed actions come first, in this order; the others follow in the order
    /// the printer offers them. An id the printer does not offer is ignored.
    /// </summary>
    public IReadOnlyList<string> Order { get; init; } = [];
}
