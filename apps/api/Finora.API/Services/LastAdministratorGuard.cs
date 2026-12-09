using Finora.Infrastructure.Identity;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Services;

public sealed class LastAdministratorGuard(FinoraDbContext db)
{
    public async Task<T?> ExecuteIfNotLastAsync<T>(Guid userId, Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE \"AspNetUserRoles\" IN SHARE ROW EXCLUSIVE MODE", cancellationToken);
        var adminRoleId = await db.Roles.Where(role => role.Name == "Administrator")
            .Select(role => role.Id).SingleAsync(cancellationToken);
        var isAdmin = await db.UserRoles.AnyAsync(link => link.UserId == userId && link.RoleId == adminRoleId, cancellationToken);
        if (!isAdmin)
        {
            var result = await operation();
            await transaction.CommitAsync(cancellationToken);
            return result;
        }

        var activeCount = await db.UserRoles.CountAsync(link => link.RoleId == adminRoleId &&
            db.Users.Any(user => user.Id == link.UserId && user.IsActive), cancellationToken);
        if (activeCount <= 1)
        {
            await transaction.CommitAsync(cancellationToken);
            return default;
        }

        var operationResult = await operation();
        await transaction.CommitAsync(cancellationToken);
        return operationResult;
    }
}
