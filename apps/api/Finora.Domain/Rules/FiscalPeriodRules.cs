namespace Finora.Domain;

/// <summary>
/// Deterministic fiscal-period naming and range rules. Month names are fixed in Indonesian so
/// generated period names never depend on server culture.
/// </summary>
public static class FiscalPeriodRules
{
    public static readonly string[] MonthNames =
    [
        "Januari", "Februari", "Maret", "April", "Mei", "Juni",
        "Juli", "Agustus", "September", "Oktober", "November", "Desember"
    ];

    /// <summary>
    /// Returns the twelve monthly periods that tile the fiscal year starting at
    /// <paramref name="fiscalYearStart"/>. Handles leap years and non-January fiscal years.
    /// </summary>
    public static IEnumerable<(string Name, DateOnly Start, DateOnly End)> GetMonthlyPeriods(DateOnly fiscalYearStart)
    {
        for (var i = 0; i < 12; i++)
        {
            var start = fiscalYearStart.AddMonths(i);
            var end = start.AddMonths(1).AddDays(-1);
            yield return ($"{MonthNames[start.Month - 1]} {start.Year}", start, end);
        }
    }

    public static bool IsWithin(DateOnly start, DateOnly end, DateOnly parentStart, DateOnly parentEnd) =>
        start >= parentStart && end <= parentEnd;
}
