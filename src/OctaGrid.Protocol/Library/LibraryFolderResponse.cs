namespace OctaGrid.Protocol.Library;

/// <summary>A folder of a library.</summary>
/// <param name="Id">The folder.</param>
/// <param name="ParentId">The folder it is in; null for the library's top folder.</param>
/// <param name="Name">Its name; empty for the top folder.</param>
public sealed record LibraryFolderResponse(Guid Id, Guid? ParentId, string Name);
