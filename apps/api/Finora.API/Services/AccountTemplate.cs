using Finora.Domain.Entities;

namespace Finora.API.Services;

public sealed record TemplateAccount(string AccountCode, string AccountName, AccountType AccountType, string? ParentCode, bool IsHeader, bool IsSystemAccount, int DisplayOrder);

public static class AccountTemplate
{
    public static TemplateAccount[] Get() =>
    [
        new("1", "ASET", AccountType.Asset, null, true, true, 10),
        new("1-1000", "ASET LANCAR", AccountType.Asset, "1", true, true, 20),
        new("1-1100", "Kas", AccountType.Asset, "1-1000", false, false, 30),
        new("1-1200", "Bank", AccountType.Asset, "1-1000", false, false, 40),
        new("1-1300", "Piutang Usaha", AccountType.Asset, "1-1000", false, false, 50),
        new("1-1400", "Persediaan", AccountType.Asset, "1-1000", false, false, 60),
        new("1-1500", "Perlengkapan", AccountType.Asset, "1-1000", false, false, 70),
        new("1-2000", "ASET TIDAK LANCAR", AccountType.Asset, "1", true, true, 80),
        new("1-2100", "Aset Tetap", AccountType.Asset, "1-2000", false, false, 90),
        new("1-2200", "Akumulasi Penyusutan", AccountType.Asset, "1-2000", false, false, 100),
        new("2", "LIABILITAS", AccountType.Liability, null, true, true, 110),
        new("2-1000", "LIABILITAS JANGKA PENDEK", AccountType.Liability, "2", true, true, 120),
        new("2-1100", "Utang Usaha", AccountType.Liability, "2-1000", false, false, 130),
        new("2-1200", "Utang Pajak", AccountType.Liability, "2-1000", false, false, 140),
        new("2-1900", "Liabilitas Lainnya", AccountType.Liability, "2-1000", false, false, 150),
        new("3", "EKUITAS", AccountType.Equity, null, true, true, 160),
        new("3-1000", "Modal Pemilik", AccountType.Equity, "3", false, false, 170),
        new("3-2000", "Saldo Laba", AccountType.Equity, "3", false, false, 180),
        new("4", "PENDAPATAN", AccountType.Revenue, null, true, true, 190),
        new("4-1000", "Pendapatan Usaha", AccountType.Revenue, "4", false, false, 200),
        new("4-9000", "Pendapatan Lain-lain", AccountType.Revenue, "4", false, false, 210),
        new("5", "BEBAN", AccountType.Expense, null, true, true, 220),
        new("5-1000", "Beban Gaji", AccountType.Expense, "5", false, false, 230),
        new("5-1100", "Beban Sewa", AccountType.Expense, "5", false, false, 240),
        new("5-1200", "Beban Listrik dan Air", AccountType.Expense, "5", false, false, 250),
        new("5-1300", "Beban Administrasi", AccountType.Expense, "5", false, false, 260),
        new("5-1400", "Beban Penyusutan", AccountType.Expense, "5", false, false, 270),
        new("5-9000", "Beban Lainnya", AccountType.Expense, "5", false, false, 280)
    ];
}
