using System.Diagnostics.CodeAnalysis;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Extensions;

namespace OctaGrid.Agent.Core.Connectors;

/// <summary>The connectors the agent knows about, found by connector id.</summary>
public sealed class ConnectorRegistry
{
    private readonly Dictionary<string, IConnector> _byId = [with(StringComparer.OrdinalIgnoreCase)];
    private readonly List<IConnector> _connectors = [];
    private readonly Dictionary<string, ExtensionSource> _sources = [with(StringComparer.OrdinalIgnoreCase)];

    /// <summary>All registered connectors, in registration order.</summary>
    public IReadOnlyList<IConnector> Connectors => _connectors;

    /// <summary>Descriptors of all registered connectors, for clients.</summary>
    public IReadOnlyList<ConnectorDescriptor> Descriptors => _connectors.Select(c => c.Descriptor).ToList();

    /// <summary>Registers a connector under its id.</summary>
    /// <param name="connector">The connector.</param>
    /// <param name="source">Where the connector came from.</param>
    /// <exception cref="ArgumentException">The id is invalid or already registered.</exception>
    public ConnectorRegistry Add(IConnector connector, ExtensionSource source = ExtensionSource.BuiltIn)
    {
        ArgumentNullException.ThrowIfNull(connector);

        var id = connector.Descriptor.Id;
        if (!ExtensionId.IsValid(id))
        {
            throw new ArgumentException($"'{id}' is not a valid connector id.", nameof(connector));
        }

        if (!_byId.TryAdd(id, connector))
        {
            throw new ArgumentException($"A connector with id '{id}' is already registered.", nameof(connector));
        }

        _sources[id] = source;
        _connectors.Add(connector);
        return this;
    }

    /// <summary>
    /// Takes a connector out of the registry, for example before its extension is reloaded in developer mode.
    /// Printers that use it keep their session until the orchestrator is told to stop it.
    /// </summary>
    /// <returns>False when no such connector is registered.</returns>
    public bool Remove(string id)
    {
        if (!_byId.Remove(id, out var connector))
        {
            return false;
        }

        _connectors.Remove(connector);
        _sources.Remove(id);
        return true;
    }

    /// <summary>Where a registered connector came from.</summary>
    public ExtensionSource GetSource(string id) => _sources[id];

    /// <summary>Finds a connector by id (case-insensitive).</summary>
    public bool TryGet(string? id, [NotNullWhen(true)] out IConnector? connector)
    {
        connector = null;
        return id is not null && _byId.TryGetValue(id, out connector);
    }
}
