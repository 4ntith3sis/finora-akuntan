namespace Finora.Domain.Entities;

/// <summary>
/// Penghitung nomor transaksi per tahun + prefix (CR/CP/BR/BP/TR). Baris dimajukan atomik
/// dengan INSERT ... ON CONFLICT DO NOTHING lalu UPDATE +1 (row lock) — pola yang sama
/// dengan <see cref="JournalSequence"/> sehingga permintaan bersamaan selalu mendapat nomor
/// berbeda dan tidak bergantung pada jumlah row.
/// </summary>
public sealed class TransactionSequence
{
    public int Year { get; set; }

    /// <summary>Prefix nomor: CR, CP, BR, BP, atau TR.</summary>
    public string Prefix { get; set; } = string.Empty;

    public int LastNumber { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
