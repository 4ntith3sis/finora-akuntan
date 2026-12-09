using Finora.API.Contracts;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Ringkasan penjualan &amp; pembelian (Phase 8 §9). Hanya faktur Posted yang dihitung;
/// Draft dan Reversed tidak menjadi transaksi berjalan. Totals, ByPeriod, dan daftar
/// pihak dihitung dari filter yang sama; hanya daftar pihak yang dipaginasi.
/// </summary>
public static class InvoiceSummaryEndpoints
{
    public static void MapInvoiceSummaryEndpoints(this WebApplication app)
    {
        var reports = app.MapGroup("/api/v1/reports").RequireAuthorization("Authenticated");
        reports.MapGet("/sales-summary", SalesSummaryAsync);
        reports.MapGet("/purchase-summary", PurchaseSummaryAsync);
    }

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static async Task<IResult> SalesSummaryAsync(FinoraDbContext db, DateOnly? startDate,
        DateOnly? endDate, Guid? customerId, int page = 1, int pageSize = 20,
        CancellationToken ct = default)
    {
        if (startDate.HasValue && endDate.HasValue && endDate < startDate)
            return Invalid("Tanggal akhir harus setelah atau sama dengan tanggal awal.");
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        IQueryable<SalesInvoice> query = db.SalesInvoices.AsNoTracking()
            .Where(x => x.Status == InvoiceStatus.Posted && x.Receivable != null);
        if (startDate.HasValue) query = query.Where(x => x.InvoiceDate >= startDate.Value);
        if (endDate.HasValue) query = query.Where(x => x.InvoiceDate <= endDate.Value);
        if (customerId.HasValue) query = query.Where(x => x.CustomerId == customerId.Value);

        var totals = await query.GroupBy(_ => 1).Select(group => new SalesSummaryTotalsDto(
            group.Count(),
            group.Sum(x => x.TotalAmount),
            group.Sum(x => x.Receivable!.Status == SubledgerStatus.Paid ? 1 : 0),
            group.Sum(x => x.Receivable!.Status == SubledgerStatus.Paid ? x.TotalAmount : 0m),
            group.Sum(x => x.Receivable!.Status == SubledgerStatus.PartiallyPaid ? 1 : 0),
            group.Sum(x => x.Receivable!.Status == SubledgerStatus.PartiallyPaid ? x.TotalAmount : 0m),
            group.Sum(x => x.Receivable!.Status == SubledgerStatus.Open ? 1 : 0),
            group.Sum(x => x.Receivable!.Status == SubledgerStatus.Open ? x.TotalAmount : 0m),
            group.Sum(x => x.Receivable!.OutstandingAmount)
        )).FirstOrDefaultAsync(ct) ?? new SalesSummaryTotalsDto(0, 0m, 0, 0m, 0, 0m, 0, 0m, 0m);

        var grouped = query.GroupBy(x => new { x.CustomerId, x.Customer!.CustomerCode, x.Customer.Name })
            .Select(group => new
            {
                group.Key.CustomerId,
                group.Key.CustomerCode,
                group.Key.Name,
                InvoiceCount = group.Count(),
                TotalSales = group.Sum(x => x.TotalAmount),
                PaidCount = group.Sum(x => x.Receivable!.Status == SubledgerStatus.Paid ? 1 : 0),
                PaidAmount = group.Sum(x => x.Receivable!.Status == SubledgerStatus.Paid ? x.TotalAmount : 0m),
                PartiallyPaidCount = group.Sum(x => x.Receivable!.Status == SubledgerStatus.PartiallyPaid ? 1 : 0),
                PartiallyPaidAmount = group.Sum(x => x.Receivable!.Status == SubledgerStatus.PartiallyPaid
                    ? x.TotalAmount : 0m),
                UnpaidCount = group.Sum(x => x.Receivable!.Status == SubledgerStatus.Open ? 1 : 0),
                UnpaidAmount = group.Sum(x => x.Receivable!.Status == SubledgerStatus.Open ? x.TotalAmount : 0m),
                OutstandingAmount = group.Sum(x => x.Receivable!.OutstandingAmount)
            });
        var totalCustomers = await grouped.CountAsync(ct);
        var customerRows = await grouped
            .OrderByDescending(x => x.TotalSales).ThenBy(x => x.CustomerCode)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);
        var byCustomer = customerRows.Select(row => new SalesSummaryPartyDto(
            row.CustomerId, row.CustomerCode, row.Name, row.InvoiceCount, row.TotalSales,
            row.PaidCount, row.PaidAmount, row.PartiallyPaidCount, row.PartiallyPaidAmount,
            row.UnpaidCount, row.UnpaidAmount, row.OutstandingAmount)).ToList();

        var periodRows = await query.GroupBy(x => new { x.InvoiceDate.Year, x.InvoiceDate.Month })
            .Select(group => new
            {
                group.Key.Year,
                group.Key.Month,
                InvoiceCount = group.Count(),
                TotalSales = group.Sum(x => x.TotalAmount),
                OutstandingAmount = group.Sum(x => x.Receivable!.OutstandingAmount)
            })
            .OrderBy(x => x.Year).ThenBy(x => x.Month)
            .ToListAsync(ct);
        var byPeriod = periodRows.Select(row => new SalesSummaryPeriodDto(
            $"{row.Year:D4}-{row.Month:D2}", row.InvoiceCount, row.TotalSales, row.OutstandingAmount)).ToList();

        return Results.Ok(new ApiResponse<object>(true, "Ringkasan penjualan.",
            new SalesSummaryDto("Sales", startDate, endDate, customerId, totals, byCustomer,
                totalCustomers, page, pageSize, byPeriod)));
    }

    private static async Task<IResult> PurchaseSummaryAsync(FinoraDbContext db, DateOnly? startDate,
        DateOnly? endDate, Guid? supplierId, int page = 1, int pageSize = 20,
        CancellationToken ct = default)
    {
        if (startDate.HasValue && endDate.HasValue && endDate < startDate)
            return Invalid("Tanggal akhir harus setelah atau sama dengan tanggal awal.");
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        IQueryable<PurchaseInvoice> query = db.PurchaseInvoices.AsNoTracking()
            .Where(x => x.Status == InvoiceStatus.Posted && x.Payable != null);
        if (startDate.HasValue) query = query.Where(x => x.InvoiceDate >= startDate.Value);
        if (endDate.HasValue) query = query.Where(x => x.InvoiceDate <= endDate.Value);
        if (supplierId.HasValue) query = query.Where(x => x.SupplierId == supplierId.Value);

        var totals = await query.GroupBy(_ => 1).Select(group => new PurchaseSummaryTotalsDto(
            group.Count(),
            group.Sum(x => x.TotalAmount),
            group.Sum(x => x.Payable!.Status == SubledgerStatus.Paid ? 1 : 0),
            group.Sum(x => x.Payable!.Status == SubledgerStatus.Paid ? x.TotalAmount : 0m),
            group.Sum(x => x.Payable!.Status == SubledgerStatus.PartiallyPaid ? 1 : 0),
            group.Sum(x => x.Payable!.Status == SubledgerStatus.PartiallyPaid ? x.TotalAmount : 0m),
            group.Sum(x => x.Payable!.Status == SubledgerStatus.Open ? 1 : 0),
            group.Sum(x => x.Payable!.Status == SubledgerStatus.Open ? x.TotalAmount : 0m),
            group.Sum(x => x.Payable!.OutstandingAmount)
        )).FirstOrDefaultAsync(ct) ?? new PurchaseSummaryTotalsDto(0, 0m, 0, 0m, 0, 0m, 0, 0m, 0m);

        var grouped = query.GroupBy(x => new { x.SupplierId, x.Supplier!.SupplierCode, x.Supplier.Name })
            .Select(group => new
            {
                group.Key.SupplierId,
                group.Key.SupplierCode,
                group.Key.Name,
                InvoiceCount = group.Count(),
                TotalPurchases = group.Sum(x => x.TotalAmount),
                PaidCount = group.Sum(x => x.Payable!.Status == SubledgerStatus.Paid ? 1 : 0),
                PaidAmount = group.Sum(x => x.Payable!.Status == SubledgerStatus.Paid ? x.TotalAmount : 0m),
                PartiallyPaidCount = group.Sum(x => x.Payable!.Status == SubledgerStatus.PartiallyPaid ? 1 : 0),
                PartiallyPaidAmount = group.Sum(x => x.Payable!.Status == SubledgerStatus.PartiallyPaid
                    ? x.TotalAmount : 0m),
                UnpaidCount = group.Sum(x => x.Payable!.Status == SubledgerStatus.Open ? 1 : 0),
                UnpaidAmount = group.Sum(x => x.Payable!.Status == SubledgerStatus.Open ? x.TotalAmount : 0m),
                OutstandingAmount = group.Sum(x => x.Payable!.OutstandingAmount)
            });
        var totalSuppliers = await grouped.CountAsync(ct);
        var supplierRows = await grouped
            .OrderByDescending(x => x.TotalPurchases).ThenBy(x => x.SupplierCode)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);
        var bySupplier = supplierRows.Select(row => new PurchaseSummaryPartyDto(
            row.SupplierId, row.SupplierCode, row.Name, row.InvoiceCount, row.TotalPurchases,
            row.PaidCount, row.PaidAmount, row.PartiallyPaidCount, row.PartiallyPaidAmount,
            row.UnpaidCount, row.UnpaidAmount, row.OutstandingAmount)).ToList();

        var periodRows = await query.GroupBy(x => new { x.InvoiceDate.Year, x.InvoiceDate.Month })
            .Select(group => new
            {
                group.Key.Year,
                group.Key.Month,
                InvoiceCount = group.Count(),
                TotalPurchases = group.Sum(x => x.TotalAmount),
                OutstandingAmount = group.Sum(x => x.Payable!.OutstandingAmount)
            })
            .OrderBy(x => x.Year).ThenBy(x => x.Month)
            .ToListAsync(ct);
        var byPeriod = periodRows.Select(row => new PurchaseSummaryPeriodDto(
            $"{row.Year:D4}-{row.Month:D2}", row.InvoiceCount, row.TotalPurchases,
            row.OutstandingAmount)).ToList();

        return Results.Ok(new ApiResponse<object>(true, "Ringkasan pembelian.",
            new PurchaseSummaryDto("Purchase", startDate, endDate, supplierId, totals, bySupplier,
                totalSuppliers, page, pageSize, byPeriod)));
    }
}
