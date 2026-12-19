using CommunityToolkit.Mvvm.Messaging.Messages;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Client.Services;

/// <summary>A printer's actions or toggles changed, sent on the UI thread with the printer's id as the token.</summary>
public class PrinterActionsChangedData : ValueChangedMessage<PrinterActionsChanged>
{
    public PrinterActionsChangedData(PrinterActionsChanged changed)
        : base(changed)
    {
    }
}
