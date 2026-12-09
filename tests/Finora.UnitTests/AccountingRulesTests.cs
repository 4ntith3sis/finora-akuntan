using Finora.Domain.Entities;
using Finora.Domain;
using Finora.API.Services;

namespace Finora.UnitTests;

public sealed class AccountingRulesTests
{
    [Theory]
    [InlineData(AccountType.Asset, NormalBalance.Debit)]
    [InlineData(AccountType.Expense, NormalBalance.Debit)]
    [InlineData(AccountType.Liability, NormalBalance.Credit)]
    [InlineData(AccountType.Equity, NormalBalance.Credit)]
    [InlineData(AccountType.Revenue, NormalBalance.Credit)]
    public void Normal_balance_matches_account_type(AccountType type, NormalBalance expected) =>
        Assert.Equal(expected, AccountingRules.ExpectedNormalBalance(type));

    [Fact]
    public void Hierarchy_requires_parent_and_child_to_share_account_type()
    {
        Assert.True(AccountingRules.IsValidHierarchy(AccountType.Asset, AccountType.Asset));
        Assert.False(AccountingRules.IsValidHierarchy(AccountType.Asset, AccountType.Liability));
    }

    [Fact]
    public void Company_defaults_and_singleton_identifier_are_fixed_by_domain()
    {
        Assert.True(AccountingRules.IsValidCompanyCurrency("IDR"));
        Assert.False(AccountingRules.IsValidCompanyCurrency("USD"));
        Assert.True(AccountingRules.IsValidTimeZone("Asia/Jakarta"));
        Assert.False(AccountingRules.IsValidTimeZone("UTC"));
        Assert.True(AccountingRules.IsValidFiscalYearStartMonth(12));
        Assert.False(AccountingRules.IsValidFiscalYearStartMonth(13));
        Assert.Equal(Guid.Parse("00000000-0000-0000-0000-000000000001"), AccountingRules.SingletonCompanyId);
    }

    [Fact]
    public void Default_coa_template_has_valid_codes_hierarchy_types_and_normal_balances()
    {
        var accounts = AccountTemplate.Get();
        Assert.Equal(accounts.Length, accounts.Select(x => x.AccountCode).Distinct(StringComparer.Ordinal).Count());
        var byCode = accounts.ToDictionary(x => x.AccountCode);
        foreach (var account in accounts)
        {
            Assert.Equal(account.AccountType == Finora.Domain.Entities.AccountType.Asset || account.AccountType == Finora.Domain.Entities.AccountType.Expense
                ? Finora.Domain.Entities.NormalBalance.Debit : Finora.Domain.Entities.NormalBalance.Credit,
                AccountingRules.ExpectedNormalBalance(account.AccountType));
            if (account.ParentCode is not null)
            {
                Assert.Contains(account.ParentCode, byCode.Keys);
                Assert.Equal(account.AccountType, byCode[account.ParentCode].AccountType);
            }
        }
    }
}
