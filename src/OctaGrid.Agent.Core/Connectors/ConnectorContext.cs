using Microsoft.Extensions.Logging;
using OctaGrid.Extensions.Abstractions;

namespace OctaGrid.Agent.Core.Connectors;

/// <summary>The host services handed to a connector session.</summary>
public sealed class ConnectorContext : IConnectorContext
{
    private readonly string _dataDirectory;
    private bool _created;

    /// <param name="logger">The session's logger.</param>
    /// <param name="dataDirectory">The connector's private folder; created on first use.</param>
    public ConnectorContext(ILogger logger, string dataDirectory)
    {
        Logger = logger;
        _dataDirectory = dataDirectory;
    }

    /// <summary>
    /// Default parent folder for connector data: <c>%LocalAppData%/OctaGrid.Data/connectors</c>.
    /// </summary>
    public static string DefaultRoot { get; } = Path.Combine(AgentLocalData.Root, "connectors");

    /// <summary>The folder a connector has for one printer.</summary>
    public static string FolderOf(string root, string connectorId, Guid printerId) =>
        Path.Combine(root, connectorId, printerId.ToString("N"));

    public ILogger Logger { get; }

    /// <summary>The connector's private folder. It is created the first time this property is read.</summary>
    public string DataDirectory
    {
        get
        {
            if (!_created)
            {
                Directory.CreateDirectory(_dataDirectory);
                _created = true;
            }

            return _dataDirectory;
        }
    }
}
