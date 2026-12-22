using System.Globalization;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Client.ViewModels;

/// <summary>One row of a printer's history, with its text ready to show.</summary>
public sealed class PrinterEventItem
{
    /// <summary>What <see cref="SeverityText" /> can be, one per line.</summary>
    public static string EverySeverityText { get; } = string.Join('\n', Enum.GetNames<PrinterSeverity>());

    public PrinterEventItem(PrinterEvent printerEvent)
    {
        Event = printerEvent;
    }

    public PrinterEvent Event { get; }

    public bool IsError => Event.Severity >= PrinterSeverity.Error;

    public bool IsInfo => Event.Severity <= PrinterSeverity.Info;

    public bool IsWarning => Event.Severity == PrinterSeverity.Warning;

    public string Message => Event.Message;

    public string SeverityText => Event.Severity.ToString();

    public string TimeText => Event.Timestamp.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
}
