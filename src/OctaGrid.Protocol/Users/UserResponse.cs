namespace OctaGrid.Protocol;

/// <summary>An OctaGrid user.</summary>
/// <param name="Id">The user's OctaGrid id.</param>
/// <param name="Name">The name shown for the user.</param>
/// <param name="Email">The user's email address.</param>
public record UserResponse(Guid Id, string Name, string Email);
