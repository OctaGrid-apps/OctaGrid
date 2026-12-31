using CommunityToolkit.Mvvm.Messaging.Messages;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Client.Services;

/// <summary>A place changed, or a printer was put in it or taken out, sent on the UI thread.</summary>
public class PlaceEntityChanged : ValueChangedMessage<EntityChanged>
{
    public PlaceEntityChanged(EntityChanged entity)
        : base(entity)
    {
    }
}
