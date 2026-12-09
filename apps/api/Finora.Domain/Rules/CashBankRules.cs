using System.Text.RegularExpressions;
using Finora.Domain.Entities;

namespace Finora.Domain;

/// <summary>
/// Aturan murni modul Cash &amp; Bank (Phase 6): format nomor transaksi, validasi nominal,
/// sisi transfer, aturan pencocokan rekonsiliasi, masking nomor rekening, dan selisih.
/// Tidak mengakses database sehingga tetap unit-testable secara terisolasi.
/// </summary>
public static partial class CashBankRules
{
    public const string CashReceiptPrefix = "CR";
    public const string CashPaymentPrefix = "CP";
    public const string BankReceiptPrefix = "BR";
    public const string BankPaymentPrefix = "BP";
    public const string TransferPrefix = "TR";

    [GeneratedRegex(@"^(CR|CP|BR|BP|TR)-(?<year>\d{4})-(?<seq>\d{6})$")]
    private static partial Regex NumberPattern();

    /// <summary>Format nomor transaksi: {prefix}-{tahun}-{urut 6 digit}, contoh CR-2026-000001.</summary>
    public static string FormatNumber(string prefix, int year, int sequence) => $"{prefix}-{year}-{sequence:D6}";

    public static bool TryParseNumber(string? number, out string prefix, out int year, out int sequence)
    {
        prefix = string.Empty;
        year = 0;
        sequence = 0;
        if (number is null) return false;
        var match = NumberPattern().Match(number);
        if (!match.Success) return false;
        prefix = match.Groups[1].Value;
        year = int.Parse(match.Groups["year"].Value);
        sequence = int.Parse(match.Groups["seq"].Value);
        return true;
    }

    public static bool IsKnownPrefix(string prefix) => prefix is CashReceiptPrefix or CashPaymentPrefix
        or BankReceiptPrefix or BankPaymentPrefix or TransferPrefix;

    /// <summary>Prefix nomor untuk transaksi kas (CR penerimaan, CP pengeluaran).</summary>
    public static string PrefixFor(CashTransactionType type) => type == CashTransactionType.Receipt
        ? CashReceiptPrefix
        : CashPaymentPrefix;

    /// <summary>Prefix nomor untuk transaksi bank (BR penerimaan, BP pengeluaran, TR transfer).</summary>
    public static string PrefixFor(BankTransactionType type) => type switch
    {
        BankTransactionType.Receipt => BankReceiptPrefix,
        BankTransactionType.Payment => BankPaymentPrefix,
        _ => TransferPrefix
    };

    /// <summary>Nominal transaksi wajib lebih besar dari nol dan maksimal dua desimal (NUMERIC(20,2)).</summary>
    public static string? ValidateAmount(decimal amount)
    {
        if (amount <= 0m) return "Nominal harus lebih besar dari nol.";
        if (!JournalRules.HasMaxTwoDecimals(amount)) return "Nominal uang maksimal dua desimal.";
        return null;
    }

    /// <summary>Sisi transfer (sumber dan tujuan) harus berbeda — mencegah transfer ke diri sendiri.</summary>
    public static string? ValidateDistinctAccounts(Guid sourceAccountId, Guid destinationAccountId) =>
        sourceAccountId == destinationAccountId ? "Akun sumber dan tujuan harus berbeda." : null;

    /// <summary>
    /// Aturan match rekonsiliasi (§9.4–9.5): nominal DAN arah wajib persis. <paramref name="statementEffect"/>
    /// adalah efek baris statement terhadap saldo bank (Credit − Debit), <paramref name="transactionEffect"/>
    /// adalah efek transaksi internal (pemasukan + / pengeluaran −). Tidak ada auto-adjustment.
    /// </summary>
    public static string? ValidateMatch(decimal statementEffect, decimal transactionEffect) =>
        statementEffect != transactionEffect
            ? "Nominal atau arah transaksi tidak sesuai dengan baris statement."
            : null;

    /// <summary>Validasi input nomor rekening bank: 8–34 digit angka saja.</summary>
    public static string? ValidateAccountNumber(string? accountNumber)
    {
        if (string.IsNullOrWhiteSpace(accountNumber)) return "Nomor rekening wajib diisi.";
        var trimmed = accountNumber.Trim();
        if (trimmed.Length is < 8 or > 34) return "Nomor rekening harus terdiri dari 8 sampai 34 digit.";
        foreach (var character in trimmed)
        {
            if (!char.IsAsciiDigit(character)) return "Nomor rekening hanya boleh berisi angka.";
        }
        return null;
    }

    /// <summary>
    /// Masking nomor rekening untuk tampilan dan audit: hanya 4 digit terakhir yang terlihat
    /// (§6.2 — nomor lengkap tidak diecho oleh API maupun masuk log).
    /// </summary>
    public static string MaskAccountNumber(string? accountNumber)
    {
        if (string.IsNullOrWhiteSpace(accountNumber)) return string.Empty;
        var trimmed = accountNumber.Trim();
        return trimmed.Length <= 4 ? new string('*', trimmed.Length) : $"****{trimmed[^4..]}";
    }

    /// <summary>Selisih rekonsiliasi = mutasi statement − mutasi modul internal (§9.6).</summary>
    public static decimal ComputeDifference(decimal statementMovement, decimal internalMovement) =>
        statementMovement - internalMovement;

    /// <summary>Statement konsisten bila saldo awal + mutasi baris = saldo akhir yang dicatat.</summary>
    public static bool IsStatementConsistent(decimal openingBalance, decimal statementMovement, decimal closingBalance) =>
        openingBalance + statementMovement == closingBalance;
}
