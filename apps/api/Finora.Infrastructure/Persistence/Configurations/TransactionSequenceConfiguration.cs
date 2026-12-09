using Finora.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class TransactionSequenceConfiguration : IEntityTypeConfiguration<TransactionSequence>
{
    public void Configure(EntityTypeBuilder<TransactionSequence> builder)
    {
        builder.ToTable("TransactionSequences");
        builder.HasKey(x => new { x.Year, x.Prefix });
        builder.Property(x => x.Prefix).HasMaxLength(4).IsRequired();
    }
}
