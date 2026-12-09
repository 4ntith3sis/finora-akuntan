using System.Security.Claims;
using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Supplier Management (Phase 7 §5): master data pemasok untuk subledger utang —
/// cermin persis desain pelanggan (kode unik, nama wajib, aktif/nonaktif tanpa hapus
/// fisik). Mutasi = Administrator + CSRF; baca = Authenticated.
/// </summary>
public static class SupplierEndpoints
{
    public static void MapSupplierEndpoints(this WebApplication app)
    {
        var suppliers = app.MapGroup("/api/v1/suppliers").RequireAuthorization("Authenticated");
        suppliers.MapGet("", ListAsync);
        suppliers.MapGet("/{id:guid}", GetAsync);
        suppliers.MapPost("", CreateAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
        suppliers.MapPut("/{id:guid}", UpdateAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
        suppliers.MapPatch("/{id:guid}/status", StatusAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static Guid? CurrentUserId(HttpContext context) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static IResult NotFoundResult() =>
        Results.NotFound(new ApiResponse<object>(false, "Pemasok tidak ditemukan.", null));

    // ---------- Daftar & detail ----------

    private static async Task<IResult> ListAsync(FinoraDbContext db, string? search, bool? active,
        int page = 1, int pageSize = 50, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        IQueryable<Supplier> query = db.Suppliers.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(x => x.SupplierCode.ToLower().Contains(term) || x.Name.ToLower().Contains(term) ||
                (x.ContactPerson != null && x.ContactPerson.ToLower().Contains(term)));
        }
        if (active.HasValue) query = query.Where(x => x.IsActive == active.Value);
        var total = await query.CountAsync(ct);

        var totals = await db.Payables.AsNoTracking()
            .Where(x => x.Status != SubledgerStatus.Draft && x.Status != SubledgerStatus.Reversed)
            .GroupBy(x => x.SupplierId)
            .Select(g => new { SupplierId = g.Key, Outstanding = g.Sum(x => x.OutstandingAmount), Count = g.Count() })
            .ToDictionaryAsync(x => x.SupplierId, x => new { x.Outstanding, x.Count }, ct);

        var rows = await query.OrderBy(x => x.SupplierCode)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Include(x => x.PayableAccount)
            .ToListAsync(ct);

        var items = rows.Select(x =>
            totals.TryGetValue(x.Id, out var aggregate) && aggregate is not null
                ? ToDto(x, aggregate.Count, aggregate.Outstanding)
                : ToDto(x, 0, 0m)).ToList();
        return Results.Ok(new ApiResponse<object>(true, "Daftar pemasok.",
            new { items, total, page, pageSize }));
    }

    private static async Task<IResult> GetAsync(Guid id, FinoraDbContext db, CancellationToken ct)
    {
        var row = await db.Suppliers.AsNoTracking().Include(x => x.PayableAccount)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFoundResult();
        var totals = await db.Payables.AsNoTracking()
            .Where(x => x.SupplierId == id && x.Status != SubledgerStatus.Draft && x.Status != SubledgerStatus.Reversed)
            .GroupBy(x => x.SupplierId)
            .Select(g => new { Count = g.Count(), Outstanding = g.Sum(x => x.OutstandingAmount) })
            .FirstOrDefaultAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Detail pemasok.",
            ToDto(row, totals?.Count ?? 0, totals?.Outstanding ?? 0m)));
    }

    private static SupplierDetailDto ToDto(Supplier row, int openCount, decimal outstanding) =>
        new(row.Id, row.SupplierCode, row.Name, row.ContactPerson, row.Email, row.Phone, row.Address,
            row.TaxIdentificationNumber, row.PayableAccountId, row.PayableAccount?.AccountCode,
            row.PayableAccount?.AccountName, row.PaymentTermsDays, row.IsActive, openCount, outstanding,
            row.CreatedAt, row.UpdatedAt);

    // ---------- Create ----------

    private static async Task<IResult> CreateAsync(SupplierRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var issue = await ValidateAsync(request, db, ct);
        if (issue is not null) return Invalid(issue);
        if (await db.Suppliers.AnyAsync(x => x.SupplierCode == request.SupplierCode.Trim(), ct))
            return Results.Conflict(new ApiResponse<object>(false, "Kode pemasok sudah digunakan.", null));

        var row = new Supplier
        {
            Id = Guid.NewGuid(),
            SupplierCode = request.SupplierCode.Trim(),
            Name = request.Name.Trim(),
            ContactPerson = Normalize(request.ContactPerson),
            Email = Normalize(request.Email),
            Phone = Normalize(request.Phone),
            Address = Normalize(request.Address),
            TaxIdentificationNumber = Normalize(request.TaxIdentificationNumber),
            PayableAccountId = request.PayableAccountId,
            PaymentTermsDays = request.PaymentTermsDays,
            IsActive = true
        };
        db.Suppliers.Add(row);
        audit.Add(CurrentUserId(context), "SupplierCreated", "Supplier", row.Id.ToString(),
            $"Pemasok {row.SupplierCode} {row.Name} dibuat.", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Results.Conflict(new ApiResponse<object>(false, "Kode pemasok sudah digunakan.", null));
        }
        var created = await db.Suppliers.AsNoTracking().Include(x => x.PayableAccount)
            .FirstAsync(x => x.Id == row.Id, ct);
        return Results.Created($"/api/v1/suppliers/{row.Id}",
            new ApiResponse<object>(true, "Pemasok dibuat.", ToDto(created, 0, 0m)));
    }

    // ---------- Update ----------

    private static async Task<IResult> UpdateAsync(Guid id, SupplierUpdateRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var row = await db.Suppliers.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFoundResult();
        var issue = await ValidateAsync(request, db, ct);
        if (issue is not null) return Invalid(issue);

        var changes = new List<string>();
        var code = request.SupplierCode.Trim();
        if (row.SupplierCode != code)
        {
            if (await db.Suppliers.AnyAsync(x => x.Id != id && x.SupplierCode == code, ct))
                return Results.Conflict(new ApiResponse<object>(false, "Kode pemasok sudah digunakan.", null));
            changes.Add("kode diubah");
            row.SupplierCode = code;
        }
        var name = request.Name.Trim();
        if (row.Name != name) { changes.Add("nama diubah"); row.Name = name; }
        var contact = Normalize(request.ContactPerson);
        if (row.ContactPerson != contact) { changes.Add("kontak diubah"); row.ContactPerson = contact; }
        var email = Normalize(request.Email);
        if (row.Email != email) { changes.Add("email diubah"); row.Email = email; }
        var phone = Normalize(request.Phone);
        if (row.Phone != phone) { changes.Add("telepon diubah"); row.Phone = phone; }
        var address = Normalize(request.Address);
        if (row.Address != address) { changes.Add("alamat diubah"); row.Address = address; }
        var taxId = Normalize(request.TaxIdentificationNumber);
        if (row.TaxIdentificationNumber != taxId) { changes.Add("NPWP diubah"); row.TaxIdentificationNumber = taxId; }
        if (row.PayableAccountId != request.PayableAccountId)
        {
            changes.Add("akun utang diubah");
            row.PayableAccountId = request.PayableAccountId;
        }
        if (row.PaymentTermsDays != request.PaymentTermsDays)
        {
            changes.Add("syarat bayar diubah");
            row.PaymentTermsDays = request.PaymentTermsDays;
        }
        if (changes.Count == 0)
            return Results.Ok(new ApiResponse<object>(true, "Tidak ada perubahan pada pemasok.", null));

        audit.Add(CurrentUserId(context), "SupplierUpdated", "Supplier", id.ToString(),
            $"Pemasok {row.SupplierCode} diperbarui ({string.Join(", ", changes)}).", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Pemasok telah berubah. Muat ulang dan coba lagi.", null));
        }
        var updated = await db.Suppliers.AsNoTracking().Include(x => x.PayableAccount)
            .FirstAsync(x => x.Id == id, ct);
        var totals = await db.Payables.AsNoTracking()
            .Where(x => x.SupplierId == id && x.Status != SubledgerStatus.Draft && x.Status != SubledgerStatus.Reversed)
            .GroupBy(x => x.SupplierId)
            .Select(g => new { Count = g.Count(), Outstanding = g.Sum(x => x.OutstandingAmount) })
            .FirstOrDefaultAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Pemasok diperbarui.",
            ToDto(updated, totals?.Count ?? 0, totals?.Outstanding ?? 0m)));
    }

    // ---------- Aktif / nonaktif ----------

    private static async Task<IResult> StatusAsync(Guid id, StatusRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var row = await db.Suppliers.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFoundResult();
        if (row.IsActive == request.IsActive)
            return Results.Ok(new ApiResponse<object>(true, "Status pemasok tidak berubah.",
                new { row.Id, row.IsActive }));
        var previous = row.IsActive ? "aktif" : "nonaktif";
        row.IsActive = request.IsActive;
        // Whitelist §14 hanya memiliki SupplierDeactivated; aktivasi tercatat sebagai SupplierUpdated.
        var action = request.IsActive ? "SupplierUpdated" : "SupplierDeactivated";
        audit.Add(CurrentUserId(context), action, "Supplier", id.ToString(),
            $"Status pemasok {row.SupplierCode} diubah: {previous} → {(row.IsActive ? "aktif" : "nonaktif")}.",
            context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Pemasok telah berubah. Muat ulang dan coba lagi.", null));
        }
        return Results.Ok(new ApiResponse<object>(true, "Status pemasok diperbarui.",
            new { row.Id, row.IsActive }));
    }

    // ---------- Validasi bersama ----------

    private static async Task<string?> ValidateAsync(SupplierUpdateRequest request,
        FinoraDbContext db, CancellationToken ct) =>
        await ValidateCoreAsync(request.SupplierCode, request.Name, request.ContactPerson, request.Email,
            request.Phone, request.Address, request.TaxIdentificationNumber, request.PayableAccountId,
            request.PaymentTermsDays, db, ct);

    private static async Task<string?> ValidateAsync(SupplierRequest request,
        FinoraDbContext db, CancellationToken ct) =>
        await ValidateCoreAsync(request.SupplierCode, request.Name, request.ContactPerson, request.Email,
            request.Phone, request.Address, request.TaxIdentificationNumber, request.PayableAccountId,
            request.PaymentTermsDays, db, ct);

    private static async Task<string?> ValidateCoreAsync(string code, string name, string? contactPerson,
        string? email, string? phone, string? address, string? taxIdentificationNumber, Guid? payableAccountId,
        int paymentTermsDays, FinoraDbContext db, CancellationToken ct)
    {
        var codeIssue = ArApRules.ValidatePartyCode(code, "pemasok");
        if (codeIssue is not null) return codeIssue;
        var nameIssue = ArApRules.ValidatePartyName(name, "pemasok");
        if (nameIssue is not null) return nameIssue;
        if (contactPerson is { Length: > 100 }) return "Nama kontak maksimal 100 karakter.";
        if (email is { Length: > 254 }) return "Email maksimal 254 karakter.";
        if (!string.IsNullOrWhiteSpace(email) && !email.Contains('@')) return "Format email tidak valid.";
        if (phone is { Length: > 32 }) return "Telepon maksimal 32 karakter.";
        if (address is { Length: > 500 }) return "Alamat maksimal 500 karakter.";
        if (taxIdentificationNumber is { Length: > 32 }) return "NPWP maksimal 32 karakter.";
        var termsIssue = ArApRules.ValidatePaymentTerms(paymentTermsDays);
        if (termsIssue is not null) return termsIssue;
        if (payableAccountId is Guid accountId)
        {
            var accountIssue = await ValidatePayableAccountAsync(db, accountId, ct);
            if (accountIssue is not null) return accountIssue;
        }
        return null;
    }

    /// <summary>Akun utang pemetaan: ada, aktif, non-header, dan bertipe Liability (§5.1).</summary>
    internal static async Task<string?> ValidatePayableAccountAsync(FinoraDbContext db, Guid accountId,
        CancellationToken ct)
    {
        var issue = await CashBankPosting.ValidateUsableAccountAsync(db, accountId, false, ct);
        if (issue is not null) return issue;
        var account = await db.Accounts.AsNoTracking().FirstAsync(x => x.Id == accountId, ct);
        return account.AccountType == AccountType.Liability
            ? null
            : $"Akun {account.AccountCode} harus bertipe Liabilitas.";
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
