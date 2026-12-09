using Finora.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Services;

public static class BootstrapService
{
    private static readonly string[] InitialRoles = ["Administrator", "Accountant", "Viewer"];

    public static async Task RunAsync(IServiceProvider services, IConfiguration configuration, ILogger logger)
    {
        using var scope = services.CreateScope();
        var context = scope.ServiceProvider.GetService<Finora.Infrastructure.Persistence.FinoraDbContext>();
        if (context is null)
        {
            logger.LogWarning("Role bootstrap skipped because no database connection is configured.");
            return;
        }
        if (!await context.Database.CanConnectAsync())
        {
            logger.LogWarning("Role bootstrap skipped because the database cannot be reached.");
            return;
        }
        var appliedMigrations = await context.Database.GetAppliedMigrationsAsync();
        if (!appliedMigrations.Any())
        {
            logger.LogWarning("Role bootstrap skipped because no EF migrations are applied.");
            return;
        }
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<AppRole>>();
        foreach (var name in InitialRoles)
            if (!await roles.RoleExistsAsync(name))
            {
                var result = await roles.CreateAsync(new AppRole { Name = name, NormalizedName = name.ToUpperInvariant() });
                if (!result.Succeeded) throw new InvalidOperationException($"Could not create role {name}: {string.Join(",", result.Errors.Select(x => x.Code))}");
            }

        if (!bool.TryParse(configuration["Bootstrap:Enabled"], out var enabled) || !enabled) return;
        var email = configuration["Bootstrap:Email"]?.Trim();
        var password = configuration["Bootstrap:Password"];
        var fullName = configuration["Bootstrap:FullName"]?.Trim();
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password) || string.IsNullOrWhiteSpace(fullName))
            throw new InvalidOperationException("Bootstrap enabled but Bootstrap:Email, Password, and FullName are not set.");
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var existing = await manager.FindByEmailAsync(email);
        if (existing is not null)
        {
            logger.LogInformation("Bootstrap admin already exists; no changes made.");
            return;
        }
        var user = new AppUser { UserName = email, Email = email, FullName = fullName, IsActive = true, EmailConfirmed = true };
        var created = await manager.CreateAsync(user, password);
        if (!created.Succeeded) throw new InvalidOperationException($"Could not create bootstrap admin: {string.Join(",", created.Errors.Select(x => x.Code))}");
        var assigned = await manager.AddToRoleAsync(user, "Administrator");
        if (!assigned.Succeeded) throw new InvalidOperationException("Could not assign bootstrap Administrator role.");
        logger.LogInformation("Bootstrap administrator created for configured email.");
    }
}
