namespace Finora.Domain.Entities;

/// <summary>
/// Naratif Catatan atas Laporan Keuangan (CALK, Phase 5 §8). Hanya menyimpan teks
/// catatan yang dikelola pengguna — tidak pernah menyimpan angka laporan, karena
/// seluruh angka CALK diturunkan secara langsung dari data jurnal Posted.
/// </summary>
public sealed class FinancialNote
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public Guid? CreatedBy { get; set; }
    public Guid? UpdatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
