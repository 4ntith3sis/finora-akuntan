namespace Finora.Domain.Entities;

public enum FiscalPeriodType { Annual, Monthly }
public enum FiscalPeriodStatus { Open, Closed }

public sealed class FiscalPeriod
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public FiscalPeriodType PeriodType { get; set; }
    public FiscalPeriodStatus Status { get; set; } = FiscalPeriodStatus.Open;
    public bool IsCurrent { get; set; }
    public Guid? ParentPeriodId { get; set; }
    public FiscalPeriod? ParentPeriod { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
