using System.Security.Claims;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Finora.API.Endpoints;

/// <summary>
/// Validasi, pemetaan, dan penangkapan konflik bersama untuk faktur Phase 8. Semua aturan
/// angka berada di <see cref="InvoiceRules"/>; helper ini hanya menjembatani database.
/// </summary>
internal static class InvoiceShared
{
    public static Guid? CurrentUserId(HttpContext context) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    public static string? NormalizeOptional(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }

    public static string? ValidateText(string? value, string label, int maxLength, bool required)
    {
        if (string.IsNullOrWhiteSpace(value))
            return required ? $"{label} wajib diisi." : null;
        return value.Trim().Length > maxLength ? $"{label} maksimal {maxLength} karakter." : null;
    }

    public static string? ValidateLineDescription(string? value, int lineNumber) =>
        string.IsNullOrWhiteSpace(value)
            ? $"Baris {lineNumber}: deskripsi wajib diisi."
            : value.Trim().Length > 300
                ? $"Baris {lineNumber}: deskripsi maksimal 300 karakter."
                : null;

    public static string? ValidateUnit(string? value) =>
        value is { Length: > 20 } ? "Satuan maksimal 20 karakter." : null;

    public static string? ValidateLineCount(int count) =>
        count is < 1 or > 100 ? "Faktur wajib memiliki 1 sampai 100 baris." : null;

    public static string? ValidateInvoiceDate(DateOnly invoiceDate) =>
        invoiceDate == default ? "Tanggal faktur wajib diisi." : null;

    public static string? ValidateDueDate(DateOnly invoiceDate, DateOnly? dueDate) =>
        dueDate is DateOnly value ? ArApRules.ValidateDueDate(invoiceDate, value) : null;

    public static DateOnly ResolveDueDate(DateOnly invoiceDate, DateOnly? dueDate, int paymentTermsDays) =>
        dueDate ?? ArApRules.ComputeDueDate(invoiceDate, paymentTermsDays);

    public static async Task<bool> PeriodExistsAsync(FinoraDbContext db, DateOnly date, CancellationToken ct) =>
        await CashBankPosting.FindPeriodAsync(db, date, ct) is not null;

    public static async Task<string?> ValidateReceivableAccountAsync(FinoraDbContext db, Guid accountId,
        CancellationToken ct) =>
        await CashBankPosting.ValidateUsableAccountAsync(db, accountId, true, ct);

    public static async Task<string?> ValidatePayableAccountAsync(FinoraDbContext db, Guid accountId,
        CancellationToken ct)
    {
        var issue = await CashBankPosting.ValidateUsableAccountAsync(db, accountId, false, ct);
        if (issue is not null) return issue;
        var account = await db.Accounts.AsNoTracking().Where(x => x.Id == accountId)
            .Select(x => new { x.AccountCode, x.AccountType }).SingleAsync(ct);
        return account.AccountType == AccountType.Liability
            ? null
            : $"Akun {account.AccountCode} harus bertipe Liabilitas.";
    }

    public static async Task<Dictionary<Guid, Account>> LoadAccountsAsync(FinoraDbContext db,
        IEnumerable<Guid> accountIds, CancellationToken ct)
    {
        var ids = accountIds.Distinct().ToList();
        return await db.Accounts.AsNoTracking().Where(x => ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
    }

    /// <summary>Validasi akun pendapatan per baris: ada, aktif, non-header, bertipe Revenue.</summary>
    public static string? ValidateRevenueLineAccount(IReadOnlyDictionary<Guid, Account> accounts, Guid accountId,
        int lineNumber)
    {
        accounts.TryGetValue(accountId, out var account);
        return ValidateRevenueLineAccount(account, lineNumber);
    }

    /// <summary>Overload untuk entity yang sudah dimuat (dipakai validasi ulang saat posting).</summary>
    public static string? ValidateRevenueLineAccount(Account? account, int lineNumber)
    {
        if (account is null)
            return $"Baris {lineNumber}: akun pendapatan tidak ditemukan.";
        if (!account.IsActive) return $"Baris {lineNumber}: akun {account.AccountCode} tidak aktif.";
        if (account.IsHeader)
            return $"Baris {lineNumber}: akun {account.AccountCode} adalah akun header dan tidak dapat digunakan.";
        return account.AccountType == AccountType.Revenue
            ? null
            : $"Baris {lineNumber}: akun {account.AccountCode} harus bertipe Pendapatan.";
    }

    /// <summary>Validasi akun baris pembelian: ada, aktif, non-header, bertipe Beban atau Aset.</summary>
    public static string? ValidatePurchaseLineAccount(IReadOnlyDictionary<Guid, Account> accounts, Guid accountId,
        int lineNumber)
    {
        accounts.TryGetValue(accountId, out var account);
        return ValidatePurchaseLineAccount(account, lineNumber);
    }

    public static string? ValidatePurchaseLineAccount(Account? account, int lineNumber)
    {
        if (account is null)
            return $"Baris {lineNumber}: akun beban/aset tidak ditemukan.";
        if (!account.IsActive) return $"Baris {lineNumber}: akun {account.AccountCode} tidak aktif.";
        if (account.IsHeader)
            return $"Baris {lineNumber}: akun {account.AccountCode} adalah akun header dan tidak dapat digunakan.";
        return account.AccountType is AccountType.Expense or AccountType.Asset
            ? null
            : $"Baris {lineNumber}: akun {account.AccountCode} harus bertipe Beban atau Aset.";
    }

    public static InvoicePaymentStatus PaymentStatus(InvoiceStatus status, SubledgerStatus? subledgerStatus) =>
        InvoiceRules.DerivePaymentStatus(status, subledgerStatus);

    public static decimal Outstanding(decimal? subledgerOutstanding) => subledgerOutstanding ?? 0m;

    public static bool IsOverdue(SubledgerStatus? status, DateOnly dueDate, DateOnly today) =>
        status.HasValue && ArApRules.IsOverdue(status.Value, dueDate, today);

    public static string FormatMoney(decimal amount) => $"Rp{amount:N2}";

    public static string InvoiceJournalReference(string invoiceNumber, string? referenceNumber) =>
        string.IsNullOrWhiteSpace(referenceNumber) ? invoiceNumber : referenceNumber.Trim();

    public static bool IsSalesInvoiceNumberConflict(DbUpdateException exception) =>
        IsUniqueViolation(exception, "IX_SalesInvoices_InvoiceNumber");

    public static bool IsPurchaseInvoiceNumberConflict(DbUpdateException exception) =>
        IsUniqueViolation(exception, "IX_PurchaseInvoices_InvoiceNumber");

    public static bool IsPurchaseSupplierReferenceConflict(DbUpdateException exception) =>
        IsUniqueViolation(exception, "IX_PurchaseInvoices_SupplierId_SupplierInvoiceReference");

    private static bool IsUniqueViolation(DbUpdateException exception, string constraint) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        } postgre && postgre.ConstraintName == constraint;
}
