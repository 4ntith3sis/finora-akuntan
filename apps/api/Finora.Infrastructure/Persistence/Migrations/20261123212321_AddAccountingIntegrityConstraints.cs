using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finora.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountingIntegrityConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_FiscalPeriods_ParentPeriodId_StartDate_EndDate",
                table: "FiscalPeriods",
                columns: new[] { "ParentPeriodId", "StartDate", "EndDate" },
                unique: true,
                filter: "\"ParentPeriodId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FiscalPeriods_AnnualParent",
                table: "FiscalPeriods",
                sql: "(\"PeriodType\" = 0 AND \"ParentPeriodId\" IS NULL) OR (\"PeriodType\" = 1 AND \"ParentPeriodId\" IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FiscalPeriods_CurrentIsMonthly",
                table: "FiscalPeriods",
                sql: "NOT \"IsCurrent\" OR \"PeriodType\" = 1");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Accounts_NormalBalanceMatchesType",
                table: "Accounts",
                sql: "(\"AccountType\" IN (0,4) AND \"NormalBalance\" = 0) OR (\"AccountType\" IN (1,2,3) AND \"NormalBalance\" = 1)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_FiscalPeriods_ParentPeriodId_StartDate_EndDate",
                table: "FiscalPeriods");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FiscalPeriods_AnnualParent",
                table: "FiscalPeriods");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FiscalPeriods_CurrentIsMonthly",
                table: "FiscalPeriods");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Accounts_NormalBalanceMatchesType",
                table: "Accounts");
        }
    }
}
