using CommunityToolkit.Mvvm.Messaging.Messages;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Client.Services;

/// <summary>A library file or a library's folders changed, sent on the UI thread.</summary>
public class LibraryEntityChanged : ValueChangedMessage<EntityChanged>
{
    public LibraryEntityChanged(EntityChanged entity)
        : base(entity)
    {
    }
}
