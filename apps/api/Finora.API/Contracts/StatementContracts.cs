using Finora.Domain.Entities;

namespace Finora.API.Contracts;

/// <summary>
/// Baris satu akun pada laporan keuangan Phase 5. <c>AccountId</c> null berarti baris
/// turunan (mis. Laba/Rugi Periode Berjalan) yang bukan akun — tanpa drill-down.
/// </summary>
public sealed record StatementLineDto(Guid? AccountId, string AccountCode, string AccountName, decimal Amount);

/// <summary>
/// Kelompok baris pada satu bagian (akun header interim seperti "ASET LANCAR").
/// <c>Title</c> null = baris langsung di bawah bagian tanpa subjudul.
/// </summary>
public sealed record StatementGroupDto(string? Title, List<StatementLineDto> Lines, decimal Total);

/// <summary>Bagian laporan: ASET / LIABILITAS / EKUITAS (posisi keuangan) atau PENDAPATAN / BEBAN (laba rugi).</summary>
public sealed record StatementSectionDto(string Title, List<StatementGroupDto> Groups, decimal Total);

/// <summary>
/// Laporan Posisi Keuangan (point-in-time): saldo akun hingga tanggal laporan plus
/// laba/rugi periode berjalan pada bagian ekuitas (Phase 5 §6).
/// </summary>
public sealed record FinancialPositionResponse(
    DateOnly? AsOfDate,
    Guid? FiscalPeriodId,
    string? FiscalPeriodName,
    string Label,
    List<StatementSectionDto> Sections,
    decimal TotalAsset,
    decimal TotalLiability,
    decimal TotalEquity,
    decimal CurrentPeriodProfit,
    decimal Difference,
    bool IsBalanced);

/// <summary>Laporan Laba Rugi (period-based): mutasi pendapatan dan beban dalam rentang (Phase 5 §7).</summary>
public sealed record IncomeStatementResponse(
    DateOnly? StartDate,
    DateOnly? EndDate,
    Guid? FiscalPeriodId,
    string? FiscalPeriodName,
    string Label,
    List<StatementSectionDto> Sections,
    decimal TotalRevenue,
    decimal TotalExpense,
    decimal Profit,
    bool IsProfit);

/// <summary>Rincian saldo satu akun non-header pada tanggal laporan CALK — selalu diturunkan dari data Posted.</summary>
public sealed record StatementAccountDetailDto(
    Guid AccountId,
    string AccountCode,
    string AccountName,
    AccountType AccountType,
    NormalBalance NormalBalance,
    decimal Amount);

/// <summary>Fakta sistem tentang penyusunan laporan (bukan asumsi kebijakan akuntansi perusahaan).</summary>
public sealed record StatementBasisDto(string Metode, string Dasar, string MataUang, string SumberData);

/// <summary>Naratif CALK yang dikelola pengguna — tanpa angka laporan apa pun.</summary>
public sealed record FinancialNoteDto(
    Guid Id,
    string Title,
    string Content,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    Guid? CreatedBy,
    Guid? UpdatedBy);

/// <summary>Body create/update catatan CALK.</summary>
public sealed record FinancialNoteRequest(string? Title, string? Content);

/// <summary>Dokumen CALK lengkap: profil perusahaan, dasar penyusunan, rincian saldo, dan catatan naratif.</summary>
public sealed record NotesResponse(
    CompanyResponse? Company,
    DateOnly? ReportDate,
    Guid? FiscalPeriodId,
    string? FiscalPeriodName,
    string Label,
    StatementBasisDto Basis,
    List<StatementAccountDetailDto> AccountDetails,
    List<FinancialNoteDto> Notes);
