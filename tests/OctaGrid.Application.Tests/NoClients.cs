using OctaGrid.Application.Telemetry;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Application.Tests;

/// <summary>A backend without clients: what it publishes reaches nobody.</summary>
internal sealed class NoClients : IMessagePublisher
{
    public void Publish(EntityChanged entity)
    {
    }

    public void Publish(AgentConnectorsChanged changed)
    {
    }
}
