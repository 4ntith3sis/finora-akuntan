using Finora.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class JournalSequenceConfiguration : IEntityTypeConfiguration<JournalSequence>
{
    public void Configure(EntityTypeBuilder<JournalSequence> builder)
    {
        builder.ToTable("JournalSequences", table =>
        {
            table.HasCheckConstraint("CK_JournalSequences_LastNumber", "\"LastNumber\" >= 0");
        });
        builder.HasKey(x => x.Year);
        builder.Property(x => x.Year).ValueGeneratedNever();
        builder.Property(x => x.LastNumber).HasPrecision(10, 0);
    }
}
