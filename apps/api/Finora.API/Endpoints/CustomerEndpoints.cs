using System.Security.Claims;
using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Customer Management (Phase 7 §4): master data pelanggan untuk subledger piutang —
/// kode unik, nama wajib, aktif/nonaktif (tanpa hapus fisik agar histori tetap utuh),
/// bukan akun autentikasi. Mutasi = Administrator + CSRF; baca = Authenticated.
/// </summary>
public static class CustomerEndpoints
{
    public static void MapCustomerEndpoints(this WebApplication app)
    {
        var customers = app.MapGroup("/api/v1/customers").RequireAuthorization("Authenticated");
        customers.MapGet("", ListAsync);
        customers.MapGet("/{id:guid}", GetAsync);
        customers.MapPost("", CreateAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
        customers.MapPut("/{id:guid}", UpdateAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
        customers.MapPatch("/{id:guid}/status", StatusAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static Guid? CurrentUserId(HttpContext context) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static IResult NotFoundResult() =>
        Results.NotFound(new ApiResponse<object>(false, "Pelanggan tidak ditemukan.", null));

    // ---------- Daftar & detail ----------

    private static async Task<IResult> ListAsync(FinoraDbContext db, string? search, bool? active,
        int page = 1, int pageSize = 50, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        IQueryable<Customer> query = db.Customers.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(x => x.CustomerCode.ToLower().Contains(term) || x.Name.ToLower().Contains(term) ||
                (x.ContactPerson != null && x.ContactPerson.ToLower().Contains(term)));
        }
        if (active.HasValue) query = query.Where(x => x.IsActive == active.Value);
        var total = await query.CountAsync(ct);

        // Satu GROUP BY untuk seluruh agregat subledger — tanpa N+1 (§16).
        var totals = await db.Receivables.AsNoTracking()
            .Where(x => x.Status != SubledgerStatus.Draft && x.Status != SubledgerStatus.Reversed)
            .GroupBy(x => x.CustomerId)
            .Select(g => new { CustomerId = g.Key, Outstanding = g.Sum(x => x.OutstandingAmount), Count = g.Count() })
            .ToDictionaryAsync(x => x.CustomerId, x => new { x.Outstanding, x.Count }, ct);

        var rows = await query.OrderBy(x => x.CustomerCode)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Include(x => x.ReceivableAccount)
            .ToListAsync(ct);

        var items = rows.Select(x =>
            totals.TryGetValue(x.Id, out var aggregate) && aggregate is not null
                ? ToDto(x, aggregate.Count, aggregate.Outstanding)
                : ToDto(x, 0, 0m)).ToList();
        return Results.Ok(new ApiResponse<object>(true, "Daftar pelanggan.",
            new { items, total, page, pageSize }));
    }

    private static async Task<IResult> GetAsync(Guid id, FinoraDbContext db, CancellationToken ct)
    {
        var row = await db.Customers.AsNoTracking().Include(x => x.ReceivableAccount)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFoundResult();
        var totals = await db.Receivables.AsNoTracking()
            .Where(x => x.CustomerId == id && x.Status != SubledgerStatus.Draft && x.Status != SubledgerStatus.Reversed)
            .GroupBy(x => x.CustomerId)
            .Select(g => new { Count = g.Count(), Outstanding = g.Sum(x => x.OutstandingAmount) })
            .FirstOrDefaultAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Detail pelanggan.",
            ToDto(row, totals?.Count ?? 0, totals?.Outstanding ?? 0m)));
    }

    private static CustomerDetailDto ToDto(Customer row, int openCount, decimal outstanding) =>
        new(row.Id, row.CustomerCode, row.Name, row.ContactPerson, row.Email, row.Phone, row.Address,
            row.TaxIdentificationNumber, row.ReceivableAccountId, row.ReceivableAccount?.AccountCode,
            row.ReceivableAccount?.AccountName, row.PaymentTermsDays, row.IsActive, openCount, outstanding,
            row.CreatedAt, row.UpdatedAt);

    // ---------- Create ----------

    private static async Task<IResult> CreateAsync(CustomerRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var issue = await ValidateAsync(request, db, ct);
        if (issue is not null) return Invalid(issue);
        if (await db.Customers.AnyAsync(x => x.CustomerCode == request.CustomerCode.Trim(), ct))
            return Results.Conflict(new ApiResponse<object>(false, "Kode pelanggan sudah digunakan.", null));

        var row = new Customer
        {
            Id = Guid.NewGuid(),
            CustomerCode = request.CustomerCode.Trim(),
            Name = request.Name.Trim(),
            ContactPerson = Normalize(request.ContactPerson),
            Email = Normalize(request.Email),
            Phone = Normalize(request.Phone),
            Address = Normalize(request.Address),
            TaxIdentificationNumber = Normalize(request.TaxIdentificationNumber),
            ReceivableAccountId = request.ReceivableAccountId,
            PaymentTermsDays = request.PaymentTermsDays,
            IsActive = true
        };
        db.Customers.Add(row);
        audit.Add(CurrentUserId(context), "CustomerCreated", "Customer", row.Id.ToString(),
            $"Pelanggan {row.CustomerCode} {row.Name} dibuat.", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Results.Conflict(new ApiResponse<object>(false, "Kode pelanggan sudah digunakan.", null));
        }
        var created = await db.Customers.AsNoTracking().Include(x => x.ReceivableAccount)
            .FirstAsync(x => x.Id == row.Id, ct);
        return Results.Created($"/api/v1/customers/{row.Id}",
            new ApiResponse<object>(true, "Pelanggan dibuat.", ToDto(created, 0, 0m)));
    }

    // ---------- Update ----------

    private static async Task<IResult> UpdateAsync(Guid id, CustomerUpdateRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var row = await db.Customers.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFoundResult();
        var issue = await ValidateAsync(request, db, ct);
        if (issue is not null) return Invalid(issue);

        var changes = new List<string>();
        var code = request.CustomerCode.Trim();
        if (row.CustomerCode != code)
        {
            if (await db.Customers.AnyAsync(x => x.Id != id && x.CustomerCode == code, ct))
                return Results.Conflict(new ApiResponse<object>(false, "Kode pelanggan sudah digunakan.", null));
            changes.Add("kode diubah");
            row.CustomerCode = code;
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
        if (row.ReceivableAccountId != request.ReceivableAccountId)
        {
            changes.Add("akun piutang diubah");
            row.ReceivableAccountId = request.ReceivableAccountId;
        }
        if (row.PaymentTermsDays != request.PaymentTermsDays)
        {
            changes.Add("syarat bayar diubah");
            row.PaymentTermsDays = request.PaymentTermsDays;
        }
        if (changes.Count == 0)
            return Results.Ok(new ApiResponse<object>(true, "Tidak ada perubahan pada pelanggan.", null));

        audit.Add(CurrentUserId(context), "CustomerUpdated", "Customer", id.ToString(),
            $"Pelanggan {row.CustomerCode} diperbarui ({string.Join(", ", changes)}).", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Pelanggan telah berubah. Muat ulang dan coba lagi.", null));
        }
        var updated = await db.Customers.AsNoTracking().Include(x => x.ReceivableAccount)
            .FirstAsync(x => x.Id == id, ct);
        var totals = await db.Receivables.AsNoTracking()
            .Where(x => x.CustomerId == id && x.Status != SubledgerStatus.Draft && x.Status != SubledgerStatus.Reversed)
            .GroupBy(x => x.CustomerId)
            .Select(g => new { Count = g.Count(), Outstanding = g.Sum(x => x.OutstandingAmount) })
            .FirstOrDefaultAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Pelanggan diperbarui.",
            ToDto(updated, totals?.Count ?? 0, totals?.Outstanding ?? 0m)));
    }

    // ---------- Aktif / nonaktif ----------

    private static async Task<IResult> StatusAsync(Guid id, StatusRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var row = await db.Customers.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFoundResult();
        if (row.IsActive == request.IsActive)
            return Results.Ok(new ApiResponse<object>(true, "Status pelanggan tidak berubah.",
                new { row.Id, row.IsActive }));
        var previous = row.IsActive ? "aktif" : "nonaktif";
        row.IsActive = request.IsActive;
        // Whitelist §14 hanya memiliki CustomerDeactivated; aktivasi tercatat sebagai CustomerUpdated.
        var action = request.IsActive ? "CustomerUpdated" : "CustomerDeactivated";
        audit.Add(CurrentUserId(context), action, "Customer", id.ToString(),
            $"Status pelanggan {row.CustomerCode} diubah: {previous} → {(row.IsActive ? "aktif" : "nonaktif")}.",
            context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Pelanggan telah berubah. Muat ulang dan coba lagi.", null));
        }
        return Results.Ok(new ApiResponse<object>(true, "Status pelanggan diperbarui.",
            new { row.Id, row.IsActive }));
    }

    // ---------- Validasi bersama ----------

    private static async Task<string?> ValidateAsync(CustomerUpdateRequest request,
        FinoraDbContext db, CancellationToken ct) =>
        await ValidateCoreAsync(request.CustomerCode, request.Name, request.ContactPerson, request.Email,
            request.Phone, request.Address, request.TaxIdentificationNumber, request.ReceivableAccountId,
            request.PaymentTermsDays, db, ct);

    private static async Task<string?> ValidateAsync(CustomerRequest request,
        FinoraDbContext db, CancellationToken ct) =>
        await ValidateCoreAsync(request.CustomerCode, request.Name, request.ContactPerson, request.Email,
            request.Phone, request.Address, request.TaxIdentificationNumber, request.ReceivableAccountId,
            request.PaymentTermsDays, db, ct);

    private static async Task<string?> ValidateCoreAsync(string code, string name, string? contactPerson,
        string? email, string? phone, string? address, string? taxIdentificationNumber, Guid? receivableAccountId,
        int paymentTermsDays, FinoraDbContext db, CancellationToken ct)
    {
        var codeIssue = ArApRules.ValidatePartyCode(code, "pelanggan");
        if (codeIssue is not null) return codeIssue;
        var nameIssue = ArApRules.ValidatePartyName(name, "pelanggan");
        if (nameIssue is not null) return nameIssue;
        if (contactPerson is { Length: > 100 }) return "Nama kontak maksimal 100 karakter.";
        if (email is { Length: > 254 }) return "Email maksimal 254 karakter.";
        if (!string.IsNullOrWhiteSpace(email) && !email.Contains('@')) return "Format email tidak valid.";
        if (phone is { Length: > 32 }) return "Telepon maksimal 32 karakter.";
        if (address is { Length: > 500 }) return "Alamat maksimal 500 karakter.";
        if (taxIdentificationNumber is { Length: > 32 }) return "NPWP maksimal 32 karakter.";
        var termsIssue = ArApRules.ValidatePaymentTerms(paymentTermsDays);
        if (termsIssue is not null) return termsIssue;
        if (receivableAccountId is Guid accountId)
        {
            var accountIssue = await ValidateReceivableAccountAsync(db, accountId, ct);
            if (accountIssue is not null) return accountIssue;
        }
        return null;
    }

    /// <summary>Akun piutang pemetaan: ada, aktif, non-header, dan bertipe Aset (§4.1).</summary>
    internal static async Task<string?> ValidateReceivableAccountAsync(FinoraDbContext db, Guid accountId,
        CancellationToken ct) =>
        await CashBankPosting.ValidateUsableAccountAsync(db, accountId, true, ct);

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
