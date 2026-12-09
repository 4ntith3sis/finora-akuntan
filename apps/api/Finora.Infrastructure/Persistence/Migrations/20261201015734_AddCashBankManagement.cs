using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finora.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCashBankManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BankAccounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BankName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    AccountName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    AccountNumber = table.Column<string>(type: "character varying(34)", maxLength: 34, nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BankAccounts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BankAccounts_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CashAccounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CashAccounts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CashAccounts_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TransactionSequences",
                columns: table => new
                {
                    Year = table.Column<int>(type: "integer", nullable: false),
                    Prefix = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    LastNumber = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TransactionSequences", x => new { x.Year, x.Prefix });
                });

            migrationBuilder.CreateTable(
                name: "BankReconciliations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BankAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    PeriodStart = table.Column<DateOnly>(type: "date", nullable: false),
                    PeriodEnd = table.Column<DateOnly>(type: "date", nullable: false),
                    OpeningBalance = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    ClosingBalance = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CompletedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BankReconciliations", x => x.Id);
                    table.CheckConstraint("CK_BankReconciliation_Balances", "\"OpeningBalance\" >= 0 AND \"ClosingBalance\" >= 0");
                    table.CheckConstraint("CK_BankReconciliation_Completed", "\"Status\" <> 2 OR \"CompletedAt\" IS NOT NULL");
                    table.CheckConstraint("CK_BankReconciliation_Period", "\"PeriodStart\" <= \"PeriodEnd\"");
                    table.CheckConstraint("CK_BankReconciliation_Status", "\"Status\" BETWEEN 0 AND 2");
                    table.ForeignKey(
                        name: "FK_BankReconciliations_AspNetUsers_CompletedBy",
                        column: x => x.CompletedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_BankReconciliations_AspNetUsers_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_BankReconciliations_BankAccounts_BankAccountId",
                        column: x => x.BankAccountId,
                        principalTable: "BankAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BankTransactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionNumber = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Type = table.Column<int>(type: "integer", nullable: false),
                    TransferType = table.Column<int>(type: "integer", nullable: true),
                    BankAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    CounterpartAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    TransferSourceAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    TransferDestinationAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    TransactionDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ReferenceNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Amount = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    JournalEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    PostedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    PostedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReversedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ReversedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BankTransactions", x => x.Id);
                    table.CheckConstraint("CK_BankTransaction_Amount", "\"Amount\" > 0");
                    table.CheckConstraint("CK_BankTransaction_Posted", "\"Status\" <> 1 OR (\"JournalEntryId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_BankTransaction_Reversed", "\"Status\" <> 2 OR \"ReversedAt\" IS NOT NULL");
                    table.CheckConstraint("CK_BankTransaction_Roles", "(\"Type\" IN (0, 1) AND \"CounterpartAccountId\" IS NOT NULL AND \"TransferType\" IS NULL AND \"TransferSourceAccountId\" IS NULL AND \"TransferDestinationAccountId\" IS NULL) OR (\"Type\" = 2 AND \"TransferType\" IS NOT NULL AND \"CounterpartAccountId\" IS NULL AND \"TransferSourceAccountId\" IS NOT NULL AND \"TransferDestinationAccountId\" IS NOT NULL)");
                    table.CheckConstraint("CK_BankTransaction_Status", "\"Status\" BETWEEN 0 AND 2");
                    table.CheckConstraint("CK_BankTransaction_TransferKind", "\"Type\" <> 2 OR \"TransferType\" BETWEEN 0 AND 2");
                    table.CheckConstraint("CK_BankTransaction_Type", "\"Type\" BETWEEN 0 AND 2");
                    table.ForeignKey(
                        name: "FK_BankTransactions_Accounts_CounterpartAccountId",
                        column: x => x.CounterpartAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BankTransactions_Accounts_TransferDestinationAccountId",
                        column: x => x.TransferDestinationAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BankTransactions_Accounts_TransferSourceAccountId",
                        column: x => x.TransferSourceAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BankTransactions_AspNetUsers_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_BankTransactions_AspNetUsers_PostedBy",
                        column: x => x.PostedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_BankTransactions_AspNetUsers_ReversedBy",
                        column: x => x.ReversedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_BankTransactions_BankAccounts_BankAccountId",
                        column: x => x.BankAccountId,
                        principalTable: "BankAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BankTransactions_JournalEntries_JournalEntryId",
                        column: x => x.JournalEntryId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CashTransactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionNumber = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Type = table.Column<int>(type: "integer", nullable: false),
                    CashAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    CounterpartAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ReferenceNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Amount = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    JournalEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    PostedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    PostedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReversedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ReversedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CashTransactions", x => x.Id);
                    table.CheckConstraint("CK_CashTransaction_Amount", "\"Amount\" > 0");
                    table.CheckConstraint("CK_CashTransaction_Posted", "\"Status\" <> 1 OR (\"JournalEntryId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_CashTransaction_Reversed", "\"Status\" <> 2 OR \"ReversedAt\" IS NOT NULL");
                    table.CheckConstraint("CK_CashTransaction_Status", "\"Status\" BETWEEN 0 AND 2");
                    table.CheckConstraint("CK_CashTransaction_Type", "\"Type\" BETWEEN 0 AND 1");
                    table.ForeignKey(
                        name: "FK_CashTransactions_Accounts_CounterpartAccountId",
                        column: x => x.CounterpartAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CashTransactions_AspNetUsers_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CashTransactions_AspNetUsers_PostedBy",
                        column: x => x.PostedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CashTransactions_AspNetUsers_ReversedBy",
                        column: x => x.ReversedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CashTransactions_CashAccounts_CashAccountId",
                        column: x => x.CashAccountId,
                        principalTable: "CashAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CashTransactions_JournalEntries_JournalEntryId",
                        column: x => x.JournalEntryId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StatementLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ReconciliationId = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ReferenceNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Debit = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    Credit = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    ExternalReference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    MatchStatus = table.Column<int>(type: "integer", nullable: false),
                    MatchedTransactionId = table.Column<Guid>(type: "uuid", nullable: true),
                    MatchedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    MatchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StatementLines", x => x.Id);
                    table.CheckConstraint("CK_StatementLine_Amounts", "\"Debit\" >= 0 AND \"Credit\" >= 0 AND (\"Debit\" > 0 OR \"Credit\" > 0) AND NOT (\"Debit\" > 0 AND \"Credit\" > 0)");
                    table.CheckConstraint("CK_StatementLine_MatchConsistency", "(\"MatchStatus\" = 0 AND \"MatchedTransactionId\" IS NULL) OR (\"MatchStatus\" = 1 AND \"MatchedTransactionId\" IS NOT NULL)");
                    table.CheckConstraint("CK_StatementLine_MatchStatus", "\"MatchStatus\" BETWEEN 0 AND 1");
                    table.ForeignKey(
                        name: "FK_StatementLines_AspNetUsers_MatchedBy",
                        column: x => x.MatchedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_StatementLines_BankReconciliations_ReconciliationId",
                        column: x => x.ReconciliationId,
                        principalTable: "BankReconciliations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_StatementLines_BankTransactions_MatchedTransactionId",
                        column: x => x.MatchedTransactionId,
                        principalTable: "BankTransactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BankAccounts_AccountId",
                table: "BankAccounts",
                column: "AccountId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BankAccounts_BankName_AccountNumber",
                table: "BankAccounts",
                columns: new[] { "BankName", "AccountNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BankReconciliations_BankAccountId_PeriodStart_PeriodEnd",
                table: "BankReconciliations",
                columns: new[] { "BankAccountId", "PeriodStart", "PeriodEnd" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BankReconciliations_CompletedBy",
                table: "BankReconciliations",
                column: "CompletedBy");

            migrationBuilder.CreateIndex(
                name: "IX_BankReconciliations_CreatedBy",
                table: "BankReconciliations",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_BankReconciliations_Status",
                table: "BankReconciliations",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_BankAccountId_TransactionDate",
                table: "BankTransactions",
                columns: new[] { "BankAccountId", "TransactionDate" });

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_CounterpartAccountId",
                table: "BankTransactions",
                column: "CounterpartAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_CreatedBy",
                table: "BankTransactions",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_JournalEntryId",
                table: "BankTransactions",
                column: "JournalEntryId",
                unique: true,
                filter: "\"JournalEntryId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_PostedBy",
                table: "BankTransactions",
                column: "PostedBy");

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_ReversedBy",
                table: "BankTransactions",
                column: "ReversedBy");

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_Status",
                table: "BankTransactions",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_TransactionNumber",
                table: "BankTransactions",
                column: "TransactionNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_TransferDestinationAccountId",
                table: "BankTransactions",
                column: "TransferDestinationAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_TransferSourceAccountId",
                table: "BankTransactions",
                column: "TransferSourceAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_CashAccounts_AccountId",
                table: "CashAccounts",
                column: "AccountId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CashTransactions_CashAccountId_TransactionDate",
                table: "CashTransactions",
                columns: new[] { "CashAccountId", "TransactionDate" });

            migrationBuilder.CreateIndex(
                name: "IX_CashTransactions_CounterpartAccountId",
                table: "CashTransactions",
                column: "CounterpartAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_CashTransactions_CreatedBy",
                table: "CashTransactions",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_CashTransactions_JournalEntryId",
                table: "CashTransactions",
                column: "JournalEntryId",
                unique: true,
                filter: "\"JournalEntryId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CashTransactions_PostedBy",
                table: "CashTransactions",
                column: "PostedBy");

            migrationBuilder.CreateIndex(
                name: "IX_CashTransactions_ReversedBy",
                table: "CashTransactions",
                column: "ReversedBy");

            migrationBuilder.CreateIndex(
                name: "IX_CashTransactions_Status",
                table: "CashTransactions",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_CashTransactions_TransactionNumber",
                table: "CashTransactions",
                column: "TransactionNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StatementLines_MatchedBy",
                table: "StatementLines",
                column: "MatchedBy");

            migrationBuilder.CreateIndex(
                name: "IX_StatementLines_MatchedTransactionId",
                table: "StatementLines",
                column: "MatchedTransactionId",
                unique: true,
                filter: "\"MatchedTransactionId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_StatementLines_MatchStatus",
                table: "StatementLines",
                column: "MatchStatus");

            migrationBuilder.CreateIndex(
                name: "IX_StatementLines_ReconciliationId",
                table: "StatementLines",
                column: "ReconciliationId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CashTransactions");

            migrationBuilder.DropTable(
                name: "StatementLines");

            migrationBuilder.DropTable(
                name: "TransactionSequences");

            migrationBuilder.DropTable(
                name: "CashAccounts");

            migrationBuilder.DropTable(
                name: "BankReconciliations");

            migrationBuilder.DropTable(
                name: "BankTransactions");

            migrationBuilder.DropTable(
                name: "BankAccounts");
        }
    }
}
