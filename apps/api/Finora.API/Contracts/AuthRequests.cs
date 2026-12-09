namespace Finora.API.Contracts;

public sealed record LoginRequest(string Email, string Password);
public sealed record CreateUserRequest(string FullName, string Email, string Password, string[] Roles);
public sealed record UpdateUserRequest(string FullName, string Email);
public sealed record StatusRequest(bool IsActive);
public sealed record RolesRequest(string[] Roles);

public sealed record UserResponse(Guid Id, string FullName, string? Email, IReadOnlyList<string> Roles, bool IsActive)
{
    public static async Task<UserResponse> Create(Finora.Infrastructure.Identity.AppUser user,
        Microsoft.AspNetCore.Identity.UserManager<Finora.Infrastructure.Identity.AppUser> users) =>
        new(user.Id, user.FullName, user.Email, (await users.GetRolesAsync(user)).ToArray(), user.IsActive);
}
