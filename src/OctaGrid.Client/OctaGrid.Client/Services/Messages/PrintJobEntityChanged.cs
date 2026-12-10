using CommunityToolkit.Mvvm.Messaging.Messages;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Client.Services;

/// <summary>A print job started, ended or changed what it shows, sent on the UI thread.</summary>
public class PrintJobEntityChanged : ValueChangedMessage<EntityChanged>
{
    public PrintJobEntityChanged(EntityChanged entity)
        : base(entity)
    {
    }
}
