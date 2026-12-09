using System.Threading.RateLimiting;

namespace Finora.API.Services;

public static class RateLimitPartition
{
    public static RateLimitPartition<string> ByRemoteAddress(HttpContext context) =>
        System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            });
}
