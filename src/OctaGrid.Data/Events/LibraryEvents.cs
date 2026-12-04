namespace OctaGrid.Data.Events;

/// <summary>A file was added to a workspace's library.</summary>
public sealed record LibraryFileAdded(Guid FileId, Guid WorkspaceId) : DomainEvent;

/// <summary>A library file was renamed or moved.</summary>
public sealed record LibraryFileChanged(Guid FileId, Guid WorkspaceId) : DomainEvent;

/// <summary>A library file was removed. Its content is still to be deleted.</summary>
public sealed record LibraryFileDeleted(Guid FileId, Guid WorkspaceId) : DomainEvent;

/// <summary>A library's folder tree changed.</summary>
public sealed record LibraryFoldersChanged(Guid LibraryId, Guid WorkspaceId) : DomainEvent;
