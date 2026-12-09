using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class PaymentAllocationConfiguration : IEntityTypeConfiguration<PaymentAllocation>
{
    public void Configure(EntityTypeBuilder<PaymentAllocation> builder)
    {
        builder.ToTable("PaymentAllocations", table =>
        {
            table.HasCheckConstraint("CK_PaymentAllocation_Amount", "\"Amount\" > 0");
            // Tepat satu sumber pembayaran: Cash ATAU Bank, sesuai PaymentKind.
            table.HasCheckConstraint("CK_PaymentAllocation_Payment",
                "(\"PaymentKind\" = 0 AND \"CashTransactionId\" IS NOT NULL AND \"BankTransactionId\" IS NULL) OR " +
                "(\"PaymentKind\" = 1 AND \"BankTransactionId\" IS NOT NULL AND \"CashTransactionId\" IS NULL)");
            // Tepat satu subjek + pihak yang konsisten: Receivable↔Customer ATAU Payable↔Supplier.
            table.HasCheckConstraint("CK_PaymentAllocation_Subject",
                "(\"ReceivableId\" IS NOT NULL AND \"CustomerId\" IS NOT NULL AND \"PayableId\" IS NULL AND \"SupplierId\" IS NULL) OR " +
                "(\"PayableId\" IS NOT NULL AND \"SupplierId\" IS NOT NULL AND \"ReceivableId\" IS NULL AND \"CustomerId\" IS NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Amount).HasPrecision(20, 2);
        // Pasangan (pembayaran, subjek) unik — menolak double allocation pada pasangan sama.
        // Baris NULL di kolom pertama dianggap distingt oleh PostgreSQL (NULLS DISTINCT),
        // sehingga pasangan non-null inilah yang dijaga tiap indeks.
        builder.HasIndex(x => new { x.CashTransactionId, x.ReceivableId }).IsUnique();
        builder.HasIndex(x => new { x.BankTransactionId, x.ReceivableId }).IsUnique();
        builder.HasIndex(x => new { x.CashTransactionId, x.PayableId }).IsUnique();
        builder.HasIndex(x => new { x.BankTransactionId, x.PayableId }).IsUnique();
        // Kebalikan untuk daftar alokasi per transaksi/subjek (tanpa N+1).
        builder.HasIndex(x => x.ReceivableId);
        builder.HasIndex(x => x.PayableId);
        builder.HasOne(x => x.CashTransaction).WithMany().HasForeignKey(x => x.CashTransactionId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.BankTransaction).WithMany().HasForeignKey(x => x.BankTransactionId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Supplier).WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Receivable).WithMany().HasForeignKey(x => x.ReceivableId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Payable).WithMany().HasForeignKey(x => x.PayableId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
    }
}
