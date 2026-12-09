using Finora.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Finora.Infrastructure.Persistence;

public sealed class FinoraDbContextFactory : IDesignTimeDbContextFactory<FinoraDbContext>
{
    public FinoraDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__Finora")
            ?? Environment.GetEnvironmentVariable("FINORA_DESIGN_CONNECTION");
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("Set ConnectionStrings__Finora to an explicit target database before running EF tools.");
        var options = new DbContextOptionsBuilder<FinoraDbContext>().UseNpgsql(connection).Options;
        return new FinoraDbContext(options);
    }
}
