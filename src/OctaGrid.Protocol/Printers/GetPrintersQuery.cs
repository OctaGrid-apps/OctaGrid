namespace OctaGrid.Protocol.Printers;

/// <summary>Which printers of a workspace to list.</summary>
/// <param name="Enabled">Only enabled printers (true), only disabled ones (false), or all of them (null).</param>
public record GetPrintersQuery(bool? Enabled);
