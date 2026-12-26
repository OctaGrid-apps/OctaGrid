using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Application.Telemetry;

public interface IMessagePublisher
{
    public void Publish(EntityChanged entity);

    /// <summary>Tells the clients that may view the agent to read its connectors again.</summary>
    public void Publish(AgentConnectorsChanged changed);
}
