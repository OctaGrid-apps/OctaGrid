namespace OctaGrid.Protocol.Messaging;

/// <summary>The values of <see cref="EntityChanged.EntityType"/>. They are sent to clients, so they never change.</summary>
public static class EntityTypes
{
    /// <summary>A printer.</summary>
    public const string Printer = "printer";

    /// <summary>An agent.</summary>
    public const string Agent = "agent";

    /// <summary>A dashboard.</summary>
    public const string Dashboard = "dashboard";

    /// <summary>A workspace.</summary>
    public const string Workspace = "workspace";
}
