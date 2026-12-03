using OctaGrid.Protocol;

namespace OctaGrid.Client.Contracts;

public interface IUsersClient
{
    Task<UserResponse> GetCurrentUserAsync(CancellationToken cancellationToken);
}
