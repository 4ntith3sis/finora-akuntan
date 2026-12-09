namespace Finora.Domain;

/// <summary>
/// Pure Financial Statements rules (Phase 5): profit/loss and accounting-equation math.
/// Uses the same normal-balance signed convention as <see cref="LedgerRules"/> (Phase 4),
/// so Financial Position, Income Statement, General Ledger, and Trial Balance can never
/// disagree about a number. Contains no database access so it stays unit-testable.
/// </summary>
public static class StatementRules
{
    /// <summary>Laba/rugi = total pendapatan − total beban (keduanya signed pada sisi normal akun).</summary>
    public static decimal Profit(decimal totalRevenue, decimal totalExpense) =>
        totalRevenue - totalExpense;

    /// <summary>Hasil periode dianggap laba bila ≥ 0; negatif berarti rugi (tanpa nilai absolut).</summary>
    public static bool IsProfit(decimal profit) => profit >= 0m;

    /// <summary>Selisih persamaan akuntansi: Aset − (Liabilitas + Ekuitas). Nol = seimbang.</summary>
    public static decimal EquationDifference(decimal totalAsset, decimal totalLiability, decimal totalEquity) =>
        totalAsset - (totalLiability + totalEquity);

    /// <summary>Persamaan akuntansi terpenuhi bila selisihnya tepat nol.</summary>
    public static bool IsBalanced(decimal difference) => difference == 0m;
}
