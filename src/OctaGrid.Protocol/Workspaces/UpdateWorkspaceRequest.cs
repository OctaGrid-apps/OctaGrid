namespace OctaGrid.Protocol.Workspaces;

/// <summary>Renames a workspace.</summary>
/// <param name="Name">The new name shown for the workspace.</param>
public record UpdateWorkspaceRequest(string Name);
