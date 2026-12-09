namespace Finora.Domain.Entities;

public enum JournalStatus { Draft = 0, Posted = 1, Reversed = 2 }

public sealed class JournalEntry
{
    public Guid Id { get; set; }
    public string JournalNumber { get; set; } = string.Empty;
    public DateOnly JournalDate { get; set; }
    public string Description { get; set; } = string.Empty;
    public string? ReferenceNumber { get; set; }
    public JournalStatus Status { get; set; } = JournalStatus.Draft;
    public decimal TotalDebit { get; set; }
    public decimal TotalCredit { get; set; }
    public Guid FiscalPeriodId { get; set; }
    public FiscalPeriod? FiscalPeriod { get; set; }
    public Guid? CreatedBy { get; set; }
    public Guid? PostedBy { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public Guid? ReversedBy { get; set; }
    public DateTimeOffset? ReversedAt { get; set; }
    public Guid? ReversalOfJournalId { get; set; }
    public JournalEntry? ReversalOf { get; set; }
    public ICollection<JournalLine> Lines { get; set; } = new List<JournalLine>();
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
