namespace Finora.Domain.Entities;

public sealed class Company
{
    public Guid Id { get; set; }
    public string CompanyName { get; set; } = string.Empty;
    public string? BusinessName { get; set; }
    public string? BusinessType { get; set; }
    public string? BusinessField { get; set; }
    public string? TaxIdentificationNumber { get; set; }
    public string? Address { get; set; }
    public string? City { get; set; }
    public string? Province { get; set; }
    public string? PostalCode { get; set; }
    public string Country { get; set; } = "Indonesia";
    public string? PhoneNumber { get; set; }
    public string? Email { get; set; }
    public string? Website { get; set; }
    public string CurrencyCode { get; set; } = "IDR";
    public string TimeZone { get; set; } = "Asia/Jakarta";
    public int FiscalYearStartMonth { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
