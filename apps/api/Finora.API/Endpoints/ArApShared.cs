using Finora.API.Contracts;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Finora.API.Endpoints;

/// <summary>
/// Pemetaan &amp; mekanisme bersama subledger Phase 7: proyeksi DTO alokasi tunggal
/// (dipakai detail receivable, detail payable, dan daftar alokasi), kunci advisory
/// untuk alokasi bersamaan, serta penangkap konflik unique constraint.
/// </summary>
internal static class ArApShared
{
    /// <summary>
    /// Proyeksi alokasi → DTO dalam SATU query (termasuk join pembayaran, pihak, subjek,
    /// dan nama pembuat) — tanpa N+1 (§16). Pembayaran Cash dan Bank diselesaikan lewat
    /// cabang PaymentKind pada SQL yang sama.
    /// </summary>
    public static IQueryable<PaymentAllocationDto> Project(FinoraDbContext db,
        IQueryable<PaymentAllocation> source) =>
        source.Select(x => new PaymentAllocationDto(
            x.Id,
            x.PaymentKind,
            x.PaymentKind == PaymentKind.Cash ? x.CashTransactionId!.Value : x.BankTransactionId!.Value,
            x.PaymentKind == PaymentKind.Cash
                ? x.CashTransaction!.TransactionNumber
                : x.BankTransaction!.TransactionNumber,
            x.PaymentKind == PaymentKind.Cash
                ? x.CashTransaction!.TransactionDate
                : x.BankTransaction!.TransactionDate,
            x.PaymentKind == PaymentKind.Cash ? x.CashTransaction!.Amount : x.BankTransaction!.Amount,
            x.AllocationDate,
            x.Amount,
            x.CustomerId ?? x.SupplierId!.Value,
            x.Customer != null ? x.Customer.CustomerCode : x.Supplier!.SupplierCode,
            x.Customer != null ? x.Customer.Name : x.Supplier!.Name,
            x.ReceivableId ?? x.PayableId!.Value,
            x.Receivable != null ? x.Receivable.ReceivableNumber : x.Payable!.PayableNumber,
            x.PaymentKind == PaymentKind.Cash ? x.CashTransaction!.Status : x.BankTransaction!.Status,
            x.CreatedBy == null
                ? null
                : db.Users.Where(u => u.Id == x.CreatedBy).Select(u => u.FullName).FirstOrDefault(),
            x.CreatedAt));

    /// <summary>
    /// Urutan riwayat pembayaran: tanggal pembayaran lalu nomor, menurun. Pengurutan
    /// diterapkan pada SUMBER sebelum proyeksi DTO — EF tidak dapat menerjemahkan
    /// OrderBy atas anggota DTO hasil konstruksi (PaymentDate berasal dari cabang
    /// kondisional Cash|Bank), sedangkan ekspresi yang sama pada query sumber
    /// diterjemahkan menjadi ORDER BY biasa.
    /// </summary>
    public static IOrderedQueryable<PaymentAllocation> ByPaymentDescending(
        IQueryable<PaymentAllocation> source) =>
        source
            .OrderByDescending(x => x.PaymentKind == PaymentKind.Cash
                ? x.CashTransaction!.TransactionDate
                : x.BankTransaction!.TransactionDate)
            .ThenByDescending(x => x.PaymentKind == PaymentKind.Cash
                ? x.CashTransaction!.TransactionNumber
                : x.BankTransaction!.TransactionNumber);

    /// <summary>
    /// Kunci advisory transaksional (otomatis lepas saat transaksi DB berakhir) untuk
    /// MEMBAYAR dan SUBJEK alokasi. Urutan tetap pembayaran → subjek pada SEMUA
    /// permintaan sehingga tidak mungkin ada deadlock; serialisasi per kunci menjamin
    /// Σ alokasi tidak pernah melebihi nominal pembayaran/outstanding pada permintaan
    /// bersamaan (§8.4 concurrency). Tidak mengubah tabel Phase 6 apa pun.
    /// </summary>
    public static async Task AcquireAllocationLocksAsync(FinoraDbContext db, PaymentKind paymentKind,
        Guid paymentId, bool isReceivable, Guid subjectId, CancellationToken ct)
    {
        var paymentClass = paymentKind == PaymentKind.Cash ? 71001 : 71002;
        var subjectClass = isReceivable ? 72001 : 72002;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({paymentClass}, hashtext({paymentId.ToString()}))", ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({subjectClass}, hashtext({subjectId.ToString()}))", ct);
    }

    /// <summary>Nomor receivable bentrok (permintaan bersamaan) sebagai pesan 409 aman.</summary>
    public static bool IsReceivableNumberConflict(DbUpdateException exception) =>
        IsUniqueViolation(exception, "IX_Receivables_ReceivableNumber");

    /// <summary>Nomor payable bentrok (permintaan bersamaan) sebagai pesan 409 aman.</summary>
    public static bool IsPayableNumberConflict(DbUpdateException exception) =>
        IsUniqueViolation(exception, "IX_Payables_PayableNumber");

    /// <summary>Pasangan (pembayaran, subjek) sudah dialokasikan — menolak double allocation (§8.4).</summary>
    public static bool IsAllocationConflict(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "IX_PaymentAllocations_CashTransactionId_ReceivableId"
                or "IX_PaymentAllocations_BankTransactionId_ReceivableId"
                or "IX_PaymentAllocations_CashTransactionId_PayableId"
                or "IX_PaymentAllocations_BankTransactionId_PayableId"
        };

    private static bool IsUniqueViolation(DbUpdateException exception, string constraint) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        } postgre && postgre.ConstraintName == constraint;
}
