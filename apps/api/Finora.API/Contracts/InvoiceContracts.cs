using Finora.Domain.Entities;

namespace Finora.API.Contracts;

// ============================================================================
// Faktur Penjualan & Pembelian (Phase 8) — kontrak DTO. Entity database tidak
// pernah diekspos; semua angka uang dihitung ulang di backend.
// ============================================================================

// ---------- Faktur penjualan ----------

public sealed record SalesInvoiceLineRequest(string Description, decimal Quantity, string? Unit,
    decimal UnitPrice, decimal DiscountAmount, Guid RevenueAccountId);

/// <summary>
/// Request create/update Draft. Total tidak dikirim klien; backend menghitung subtotal,
/// diskon header, dan total dari baris. Diskon pajak tidak diimplementasikan karena belum
/// ada konfigurasi akun pajak yang sah (didokumentasikan di docs/sales-purchase-management.md).
/// </summary>
public sealed record SalesInvoiceRequest(Guid CustomerId, DateOnly InvoiceDate, DateOnly? DueDate,
    string Description, string? ReferenceNumber, decimal DiscountAmount, Guid? ReceivableAccountId,
    List<SalesInvoiceLineRequest>? Lines);

public sealed record SalesInvoiceLineDto(int LineNumber, string Description, decimal Quantity, string? Unit,
    decimal UnitPrice, decimal DiscountAmount, decimal LineTotal, Guid RevenueAccountId,
    string RevenueAccountCode, string RevenueAccountName);

public sealed record SalesInvoiceListItemDto(Guid Id, string InvoiceNumber, Guid CustomerId,
    string CustomerCode, string CustomerName, DateOnly InvoiceDate, DateOnly DueDate, string Description,
    string? ReferenceNumber, decimal Subtotal, decimal DiscountAmount, decimal TotalAmount,
    InvoiceStatus Status, InvoicePaymentStatus PaymentStatus, decimal OutstandingAmount,
    Guid ReceivableAccountId, string ReceivableAccountCode, string ReceivableAccountName,
    Guid? ReceivableId, string? ReceivableNumber, SubledgerStatus? ReceivableStatus, bool IsOverdue,
    Guid? JournalId, string? JournalNumber, string? CreatedByName, DateTimeOffset CreatedAt);

public sealed record SalesInvoiceDetailDto(Guid Id, string InvoiceNumber, Guid CustomerId,
    string CustomerCode, string CustomerName, DateOnly InvoiceDate, DateOnly DueDate, string Description,
    string? ReferenceNumber, decimal Subtotal, decimal DiscountAmount, decimal TotalAmount,
    InvoiceStatus Status, InvoicePaymentStatus PaymentStatus, decimal OutstandingAmount,
    Guid ReceivableAccountId, string ReceivableAccountCode, string ReceivableAccountName,
    Guid? ReceivableId, string? ReceivableNumber, SubledgerStatus? ReceivableStatus, bool IsOverdue,
    Guid? JournalId, string? JournalNumber, Guid? ReversalJournalId, string? ReversalJournalNumber,
    List<SalesInvoiceLineDto> Lines, List<PaymentAllocationDto> Payments,
    string? CreatedByName, DateTimeOffset CreatedAt, string? PostedByName, DateTimeOffset? PostedAt,
    string? ReversedByName, DateTimeOffset? ReversedAt);

// ---------- Faktur pembelian ----------

public sealed record PurchaseInvoiceLineRequest(string Description, decimal Quantity, string? Unit,
    decimal UnitPrice, decimal DiscountAmount, Guid AccountId);

/// <summary>
/// Request create/update Draft faktur pembelian. SupplierInvoiceReference opsional;
/// bila diisi harus unik per pemasok (dokumen pemasok yang sama tidak dicatat dua kali).
/// </summary>
public sealed record PurchaseInvoiceRequest(Guid SupplierId, string? SupplierInvoiceReference,
    DateOnly InvoiceDate, DateOnly? DueDate, string Description, string? ReferenceNumber,
    decimal DiscountAmount, Guid? PayableAccountId, List<PurchaseInvoiceLineRequest>? Lines);

public sealed record PurchaseInvoiceLineDto(int LineNumber, string Description, decimal Quantity, string? Unit,
    decimal UnitPrice, decimal DiscountAmount, decimal LineTotal, Guid AccountId, string AccountCode,
    string AccountName);

public sealed record PurchaseInvoiceListItemDto(Guid Id, string InvoiceNumber, Guid SupplierId,
    string SupplierCode, string SupplierName, string? SupplierInvoiceReference, DateOnly InvoiceDate,
    DateOnly DueDate, string Description, string? ReferenceNumber, decimal Subtotal, decimal DiscountAmount,
    decimal TotalAmount, InvoiceStatus Status, InvoicePaymentStatus PaymentStatus, decimal OutstandingAmount,
    Guid PayableAccountId, string PayableAccountCode, string PayableAccountName,
    Guid? PayableId, string? PayableNumber, SubledgerStatus? PayableStatus, bool IsOverdue,
    Guid? JournalId, string? JournalNumber, string? CreatedByName, DateTimeOffset CreatedAt);

public sealed record PurchaseInvoiceDetailDto(Guid Id, string InvoiceNumber, Guid SupplierId,
    string SupplierCode, string SupplierName, string? SupplierInvoiceReference, DateOnly InvoiceDate,
    DateOnly DueDate, string Description, string? ReferenceNumber, decimal Subtotal, decimal DiscountAmount,
    decimal TotalAmount, InvoiceStatus Status, InvoicePaymentStatus PaymentStatus, decimal OutstandingAmount,
    Guid PayableAccountId, string PayableAccountCode, string PayableAccountName,
    Guid? PayableId, string? PayableNumber, SubledgerStatus? PayableStatus, bool IsOverdue,
    Guid? JournalId, string? JournalNumber, Guid? ReversalJournalId, string? ReversalJournalNumber,
    List<PurchaseInvoiceLineDto> Lines, List<PaymentAllocationDto> Payments,
    string? CreatedByName, DateTimeOffset CreatedAt, string? PostedByName, DateTimeOffset? PostedAt,
    string? ReversedByName, DateTimeOffset? ReversedAt);

// ---------- Ringkasan penjualan & pembelian ----------

public sealed record SalesSummaryTotalsDto(int InvoiceCount, decimal TotalSales,
    int PaidCount, decimal PaidAmount, int PartiallyPaidCount, decimal PartiallyPaidAmount,
    int UnpaidCount, decimal UnpaidAmount, decimal OutstandingAmount);

public sealed record SalesSummaryPartyDto(Guid CustomerId, string CustomerCode, string CustomerName,
    int InvoiceCount, decimal TotalSales, int PaidCount, decimal PaidAmount,
    int PartiallyPaidCount, decimal PartiallyPaidAmount, int UnpaidCount, decimal UnpaidAmount,
    decimal OutstandingAmount);

public sealed record SalesSummaryPeriodDto(string Period, int InvoiceCount, decimal TotalSales,
    decimal OutstandingAmount);

/// <summary>
/// Ringkasan penjualan hanya faktur Posted (Draft &amp; Reversed tidak dihitung sebagai
/// transaksi berjalan). Totals mencakup seluruh filter; ByCustomer dipaginasi; ByPeriod
/// mencakup seluruh periode dalam filter.
/// </summary>
public sealed record SalesSummaryDto(string Kind, DateOnly? StartDate, DateOnly? EndDate,
    Guid? CustomerId, SalesSummaryTotalsDto Totals, List<SalesSummaryPartyDto> ByCustomer,
    int TotalCustomers, int Page, int PageSize, List<SalesSummaryPeriodDto> ByPeriod);

public sealed record PurchaseSummaryTotalsDto(int InvoiceCount, decimal TotalPurchases,
    int PaidCount, decimal PaidAmount, int PartiallyPaidCount, decimal PartiallyPaidAmount,
    int UnpaidCount, decimal UnpaidAmount, decimal OutstandingAmount);

public sealed record PurchaseSummaryPartyDto(Guid SupplierId, string SupplierCode, string SupplierName,
    int InvoiceCount, decimal TotalPurchases, int PaidCount, decimal PaidAmount,
    int PartiallyPaidCount, decimal PartiallyPaidAmount, int UnpaidCount, decimal UnpaidAmount,
    decimal OutstandingAmount);

public sealed record PurchaseSummaryPeriodDto(string Period, int InvoiceCount, decimal TotalPurchases,
    decimal OutstandingAmount);

public sealed record PurchaseSummaryDto(string Kind, DateOnly? StartDate, DateOnly? EndDate,
    Guid? SupplierId, PurchaseSummaryTotalsDto Totals, List<PurchaseSummaryPartyDto> BySupplier,
    int TotalSuppliers, int Page, int PageSize, List<PurchaseSummaryPeriodDto> ByPeriod);
