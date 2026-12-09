using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Kategori aset tetap (Phase 9). Kategori hanya menyimpan akun default dan kebijakan
/// penyusutan; register aset menyalin nilainya saat aset dibuat agar perubahan kategori
/// tidak mengubah histori aset yang sudah ada.
/// </summary>
public static class FixedAssetCategoryEndpoints
{
    public static void MapFixedAssetCategoryEndpoints(this WebApplication app)
    {
        var categories = app.MapGroup("/api/v1/fixed-assets/categories").RequireAuthorization("Authenticated");
        categories.MapGet("", ListAsync);
        categories.MapGet("/{id:guid}", GetAsync);
        categories.MapPost("", CreateAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        categories.MapPut("/{id:guid}", UpdateAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        categories.MapPatch("/{id:guid}/status", StatusAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static IResult NotFoundResult() =>
        Results.NotFound(new ApiResponse<object>(false, "Kategori aset tidak ditemukan.", null));

    private static IResult Conflict(string message) =>
        Results.Conflict(new ApiResponse<object>(false, message, null));

    private static async Task<IResult> ListAsync(FinoraDbContext db, string? search, bool? active,
        int page = 1, int pageSize = 50, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.FixedAssetCategories.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(x => x.CategoryCode.ToLower().Contains(term) ||
                x.CategoryName.ToLower().Contains(term));
        }
        if (active.HasValue) query = query.Where(x => x.IsActive == active.Value);
        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderBy(x => x.CategoryCode)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Include(x => x.AssetAccount)
            .Include(x => x.AccumulatedDepreciationAccount)
            .Include(x => x.DepreciationExpenseAccount)
            .Include(x => x.GainOnDisposalAccount)
            .Include(x => x.LossOnDisposalAccount)
            .AsSplitQuery()
            .ToListAsync(ct);
        var ids = rows.Select(x => x.Id).ToList();
        var counts = await db.FixedAssets.AsNoTracking().Where(x => ids.Contains(x.CategoryId))
            .GroupBy(x => x.CategoryId).Select(g => new { CategoryId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CategoryId, x => x.Count, ct);
        var items = rows.Select(x => FixedAssetShared.MapCategory(x, counts.GetValueOrDefault(x.Id))).ToList();
        return Results.Ok(new ApiResponse<object>(true, "Daftar kategori aset.",
            new { items, total, page, pageSize }));
    }

    private static async Task<IResult> GetAsync(Guid id, FinoraDbContext db, CancellationToken ct)
    {
        var row = await LoadAsync(db, id, ct);
        if (row is null) return NotFoundResult();
        var count = await db.FixedAssets.AsNoTracking().CountAsync(x => x.CategoryId == id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Detail kategori aset.",
            FixedAssetShared.MapCategory(row, count)));
    }

    private static async Task<IResult> CreateAsync(FixedAssetCategoryRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var code = NormalizeCode(request.CategoryCode);
        var codeIssue = ValidateCode(code);
        if (codeIssue is not null) return Invalid(codeIssue);
        var nameIssue = FixedAssetShared.ValidateText(request.CategoryName, "Nama kategori", 150, true);
        if (nameIssue is not null) return Invalid(nameIssue);
        var descriptionIssue = FixedAssetShared.ValidateText(request.Description, "Deskripsi", 500, false);
        if (descriptionIssue is not null) return Invalid(descriptionIssue);
        if (request.DefaultUsefulLifeMonths <= 0 || request.DefaultUsefulLifeMonths > FixedAssetRules.MaxUsefulLifeMonths)
            return Invalid($"Masa manfaat default harus 1 sampai {FixedAssetRules.MaxUsefulLifeMonths} bulan.");
        if (request.DefaultDepreciationMethod != DepreciationMethod.StraightLine)
            return Invalid("Metode penyusutan yang didukung Phase 9 hanya Straight Line.");
        if (await db.FixedAssetCategories.AnyAsync(x => x.CategoryCode == code, ct))
            return Conflict("Kode kategori aset sudah digunakan.");
        var accountIssue = await FixedAssetShared.ValidateCategoryAccountsAsync(db, request.AssetAccountId,
            request.AccumulatedDepreciationAccountId, request.DepreciationExpenseAccountId,
            request.GainOnDisposalAccountId, request.LossOnDisposalAccountId, ct);
        if (accountIssue is not null) return Invalid(accountIssue);

        var category = new FixedAssetCategory
        {
            Id = Guid.NewGuid(),
            CategoryCode = code,
            CategoryName = request.CategoryName.Trim(),
            Description = FixedAssetShared.NormalizeOptional(request.Description, 500),
            AssetAccountId = request.AssetAccountId,
            AccumulatedDepreciationAccountId = request.AccumulatedDepreciationAccountId,
            DepreciationExpenseAccountId = request.DepreciationExpenseAccountId,
            GainOnDisposalAccountId = request.GainOnDisposalAccountId,
            LossOnDisposalAccountId = request.LossOnDisposalAccountId,
            DefaultUsefulLifeMonths = request.DefaultUsefulLifeMonths,
            DefaultDepreciationMethod = DepreciationMethod.StraightLine,
            IsActive = true
        };
        db.FixedAssetCategories.Add(category);
        audit.Add(FixedAssetShared.CurrentUserId(context), "FixedAssetCategoryCreated", "FixedAssetCategory",
            category.Id.ToString(), $"Kategori aset {category.CategoryCode} dibuat.", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (FixedAssetShared.IsCategoryCodeConflict(ex))
        {
            return Conflict("Kode kategori aset sudah digunakan.");
        }
        var saved = await LoadAsync(db, category.Id, ct);
        return Results.Created($"/api/v1/fixed-assets/categories/{category.Id}",
            new ApiResponse<object>(true, "Kategori aset dibuat.", FixedAssetShared.MapCategory(saved!, 0)));
    }

    private static async Task<IResult> UpdateAsync(Guid id, FixedAssetCategoryRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var category = await db.FixedAssetCategories.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (category is null) return NotFoundResult();
        var code = NormalizeCode(request.CategoryCode);
        var codeIssue = ValidateCode(code);
        if (codeIssue is not null) return Invalid(codeIssue);
        var nameIssue = FixedAssetShared.ValidateText(request.CategoryName, "Nama kategori", 150, true);
        if (nameIssue is not null) return Invalid(nameIssue);
        var descriptionIssue = FixedAssetShared.ValidateText(request.Description, "Deskripsi", 500, false);
        if (descriptionIssue is not null) return Invalid(descriptionIssue);
        if (request.DefaultUsefulLifeMonths <= 0 || request.DefaultUsefulLifeMonths > FixedAssetRules.MaxUsefulLifeMonths)
            return Invalid($"Masa manfaat default harus 1 sampai {FixedAssetRules.MaxUsefulLifeMonths} bulan.");
        if (request.DefaultDepreciationMethod != DepreciationMethod.StraightLine)
            return Invalid("Metode penyusutan yang didukung Phase 9 hanya Straight Line.");
        if (await db.FixedAssetCategories.AnyAsync(x => x.Id != id && x.CategoryCode == code, ct))
            return Conflict("Kode kategori aset sudah digunakan.");
        var accountIssue = await FixedAssetShared.ValidateCategoryAccountsAsync(db, request.AssetAccountId,
            request.AccumulatedDepreciationAccountId, request.DepreciationExpenseAccountId,
            request.GainOnDisposalAccountId, request.LossOnDisposalAccountId, ct);
        if (accountIssue is not null) return Invalid(accountIssue);

        category.CategoryCode = code;
        category.CategoryName = request.CategoryName.Trim();
        category.Description = FixedAssetShared.NormalizeOptional(request.Description, 500);
        category.AssetAccountId = request.AssetAccountId;
        category.AccumulatedDepreciationAccountId = request.AccumulatedDepreciationAccountId;
        category.DepreciationExpenseAccountId = request.DepreciationExpenseAccountId;
        category.GainOnDisposalAccountId = request.GainOnDisposalAccountId;
        category.LossOnDisposalAccountId = request.LossOnDisposalAccountId;
        category.DefaultUsefulLifeMonths = request.DefaultUsefulLifeMonths;
        category.DefaultDepreciationMethod = DepreciationMethod.StraightLine;
        audit.Add(FixedAssetShared.CurrentUserId(context), "FixedAssetCategoryUpdated", "FixedAssetCategory",
            id.ToString(), $"Kategori aset {category.CategoryCode} diperbarui.", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (FixedAssetShared.IsCategoryCodeConflict(ex))
        {
            return Conflict("Kode kategori aset sudah digunakan.");
        }
        var saved = await LoadAsync(db, id, ct);
        var count = await db.FixedAssets.AsNoTracking().CountAsync(x => x.CategoryId == id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Kategori aset diperbarui.",
            FixedAssetShared.MapCategory(saved!, count)));
    }

    private static async Task<IResult> StatusAsync(Guid id, FixedAssetCategoryStatusRequest request,
        FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var category = await db.FixedAssetCategories.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (category is null) return NotFoundResult();
        if (category.IsActive == request.IsActive)
            return Results.Ok(new ApiResponse<object>(true, "Status kategori aset tidak berubah.",
                new { category.Id, category.IsActive }));
        category.IsActive = request.IsActive;
        audit.Add(FixedAssetShared.CurrentUserId(context),
            request.IsActive ? "FixedAssetCategoryActivated" : "FixedAssetCategoryDeactivated",
            "FixedAssetCategory", id.ToString(), $"Status kategori {category.CategoryCode} diubah.", context);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Status kategori aset diperbarui.",
            new { category.Id, category.IsActive }));
    }

    private static async Task<FixedAssetCategory?> LoadAsync(FinoraDbContext db, Guid id, CancellationToken ct) =>
        await db.FixedAssetCategories.AsNoTracking()
            .Include(x => x.AssetAccount)
            .Include(x => x.AccumulatedDepreciationAccount)
            .Include(x => x.DepreciationExpenseAccount)
            .Include(x => x.GainOnDisposalAccount)
            .Include(x => x.LossOnDisposalAccount)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id, ct);

    private static string NormalizeCode(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();

    private static string? ValidateCode(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "Kode kategori wajib diisi.";
        if (code.Length > 32) return "Kode kategori maksimal 32 karakter.";
        return code.All(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.')
            ? null
            : "Kode kategori hanya boleh berisi huruf, angka, titik, garis bawah, atau tanda hubung.";
    }
}
