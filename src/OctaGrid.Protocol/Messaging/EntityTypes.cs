namespace OctaGrid.Protocol.Messaging;

/// <summary>The values of <see cref="EntityChanged.EntityType"/>. They are sent to clients, so they never change.</summary>
public static class EntityTypes
{
    /// <summary>A printer.</summary>
    public const string Printer = "printer";

    /// <summary>An agent.</summary>
    public const string Agent = "agent";

    /// <summary>A place of a workspace where printers stand: it changed, or a printer was put in it or taken out.</summary>
    public const string Place = "place";

    /// <summary>A workspace.</summary>
    public const string Workspace = "workspace";

    /// <summary>A file in a workspace's library.</summary>
    public const string LibraryFile = "library-file";

    /// <summary>The folder tree of a workspace's library.</summary>
    public const string Library = "library";

    /// <summary>A print job in a workspace's print history: it started, ended, or its picture changed.</summary>
    public const string PrintJob = "print-job";
}
