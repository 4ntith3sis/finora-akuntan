namespace Finora.API.Contracts;

public sealed record CompanyRequest(
    string CompanyName,
    string? BusinessName,
    string? BusinessType,
    string? BusinessField,
    string? TaxIdentificationNumber,
    string? Address,
    string? City,
    string? Province,
    string? PostalCode,
    string? Country,
    string? PhoneNumber,
    string? Email,
    string? Website,
    string? CurrencyCode,
    string? TimeZone,
    int FiscalYearStartMonth);
