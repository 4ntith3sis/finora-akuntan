using Finora.Domain;
using Finora.Domain.Entities;

namespace Finora.UnitTests;

public sealed class PeriodEndRulesTests
{
    [Fact]
    public void Workflow_transitions_follow_the_documented_sequence()
    {
        Assert.Null(PeriodEndRules.ValidateTransition(PeriodEndStatus.NotStarted, PeriodEndStatus.InProgress));
        Assert.Null(PeriodEndRules.ValidateTransition(PeriodEndStatus.InProgress, PeriodEndStatus.ReadyForReview));
        Assert.Null(PeriodEndRules.ValidateTransition(PeriodEndStatus.ReadyForReview, PeriodEndStatus.ReadyToClose));
        Assert.Null(PeriodEndRules.ValidateTransition(PeriodEndStatus.ReadyToClose, PeriodEndStatus.Closed));
        Assert.Null(PeriodEndRules.ValidateTransition(PeriodEndStatus.Closed, PeriodEndStatus.Reopened));
        Assert.Null(PeriodEndRules.ValidateTransition(PeriodEndStatus.Reopened, PeriodEndStatus.InProgress));
    }

    [Fact]
    public void Workflow_transitions_cannot_skip_stages_or_reopen_open_period()
    {
        Assert.NotNull(PeriodEndRules.ValidateTransition(PeriodEndStatus.NotStarted, PeriodEndStatus.ReadyForReview));
        Assert.NotNull(PeriodEndRules.ValidateTransition(PeriodEndStatus.InProgress, PeriodEndStatus.Closed));
        Assert.NotNull(PeriodEndRules.ValidateTransition(PeriodEndStatus.ReadyForReview, PeriodEndStatus.Closed));
        Assert.NotNull(PeriodEndRules.ValidateTransition(PeriodEndStatus.Reopened, PeriodEndStatus.Closed));
        Assert.NotNull(PeriodEndRules.ValidateTransition(PeriodEndStatus.Closed, PeriodEndStatus.InProgress));
    }

    [Fact]
    public void Closing_is_blocked_only_by_failed_blocker_items()
    {
        var items = new List<(PeriodChecklistStatus Status, bool IsBlocker)>
        {
            (PeriodChecklistStatus.Passed, true),
            (PeriodChecklistStatus.Warning, false)
        };
        Assert.Equal(PeriodValidationOverallStatus.Warning, PeriodEndRules.Overall(items));
        Assert.True(PeriodEndRules.CanClose(PeriodEndRules.Overall(items)));

        items.Add((PeriodChecklistStatus.Failed, false));
        Assert.NotEqual(PeriodValidationOverallStatus.Failed, PeriodEndRules.Overall(items));
        Assert.True(PeriodEndRules.CanClose(PeriodEndRules.Overall(items)));

        items.Add((PeriodChecklistStatus.Failed, true));
        Assert.Equal(PeriodValidationOverallStatus.Failed, PeriodEndRules.Overall(items));
        Assert.False(PeriodEndRules.CanClose(PeriodEndRules.Overall(items)));
    }

    [Fact]
    public void Reopen_reason_is_mandatory_and_bounded()
    {
        Assert.NotNull(PeriodEndRules.ValidateReopenReason(null));
        Assert.NotNull(PeriodEndRules.ValidateReopenReason("   "));
        Assert.NotNull(PeriodEndRules.ValidateReopenReason(new string('x', 501)));
        Assert.Null(PeriodEndRules.ValidateReopenReason("Koreksi jurnal setelah audit."));
    }

    [Fact]
    public void Closing_account_must_be_active_non_header_equity()
    {
        var valid = new Account
        {
            AccountCode = "3101", AccountName = "Laba Ditahan", AccountType = AccountType.Equity,
            NormalBalance = NormalBalance.Credit, IsActive = true, IsHeader = false
        };
        Assert.Null(PeriodEndRules.ValidateClosingAccount(valid));

        valid.IsHeader = true;
        Assert.NotNull(PeriodEndRules.ValidateClosingAccount(valid));
        valid.IsHeader = false;
        valid.IsActive = false;
        Assert.NotNull(PeriodEndRules.ValidateClosingAccount(valid));
        valid.IsActive = true;
        valid.AccountType = AccountType.Revenue;
        Assert.NotNull(PeriodEndRules.ValidateClosingAccount(valid));
        Assert.NotNull(PeriodEndRules.ValidateClosingAccount(null));
    }

    [Fact]
    public void Labels_are_indonesian_and_stable()
    {
        Assert.Equal("Belum dimulai", PeriodEndRules.StatusLabel(PeriodEndStatus.NotStarted));
        Assert.Equal("Siap direview", PeriodEndRules.StatusLabel(PeriodEndStatus.ReadyForReview));
        Assert.Equal("Lulus dengan peringatan", PeriodEndRules.OverallLabel(PeriodValidationOverallStatus.Warning));
    }
}
