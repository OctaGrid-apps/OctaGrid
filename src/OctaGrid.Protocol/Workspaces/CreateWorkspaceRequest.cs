namespace OctaGrid.Protocol.Workspaces;

/// <summary>Creates a workspace; the user who creates it becomes its owner.</summary>
/// <param name="Name">The name shown for the workspace.</param>
public record CreateWorkspaceRequest(string Name);
