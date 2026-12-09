using Microsoft.AspNetCore.Identity;

namespace Finora.Infrastructure.Identity;

public sealed class AppRole : IdentityRole<Guid>
{
    public DateTimeOffset CreatedAt { get; set; }
}
