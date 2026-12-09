using Finora.Domain.Entities;
using Finora.Domain;

namespace Finora.API.Contracts;

public sealed record CompanyResponse(Guid Id, string CompanyName, string? BusinessName, string? BusinessType, string? BusinessField,
    string? TaxIdentificationNumber, string? Address, string? City, string? Province, string? PostalCode, string Country,
    string? PhoneNumber, string? Email, string? Website, string CurrencyCode, string TimeZone, int FiscalYearStartMonth,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public static CompanyResponse From(Company x) => new(x.Id, x.CompanyName, x.BusinessName, x.BusinessType,
        x.BusinessField, x.TaxIdentificationNumber, x.Address, x.City, x.Province, x.PostalCode, x.Country, x.PhoneNumber,
        x.Email, x.Website, x.CurrencyCode, x.TimeZone, x.FiscalYearStartMonth, x.CreatedAt, x.UpdatedAt);
    public static Company ToEntity(CompanyRequest r) { var x = new Company { Id = AccountingRules.SingletonCompanyId }; Apply(x, r); return x; }
    public static void Apply(Company x, CompanyRequest r)
    {
        x.CompanyName = r.CompanyName.Trim(); x.BusinessName = r.BusinessName?.Trim(); x.BusinessType = r.BusinessType?.Trim();
        x.BusinessField = r.BusinessField?.Trim(); x.TaxIdentificationNumber = r.TaxIdentificationNumber?.Trim(); x.Address = r.Address?.Trim();
        x.City = r.City?.Trim(); x.Province = r.Province?.Trim(); x.PostalCode = r.PostalCode?.Trim(); x.Country = string.IsNullOrWhiteSpace(r.Country) ? "Indonesia" : r.Country.Trim();
        x.PhoneNumber = r.PhoneNumber?.Trim(); x.Email = r.Email?.Trim(); x.Website = r.Website?.Trim(); x.CurrencyCode = r.CurrencyCode ?? "IDR";
        x.TimeZone = r.TimeZone ?? "Asia/Jakarta"; x.FiscalYearStartMonth = r.FiscalYearStartMonth;
    }
}
