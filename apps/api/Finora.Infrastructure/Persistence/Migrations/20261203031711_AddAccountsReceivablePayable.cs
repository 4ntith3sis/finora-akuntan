using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finora.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountsReceivablePayable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Customers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerCode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ContactPerson = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    Phone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    TaxIdentificationNumber = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    ReceivableAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    PaymentTermsDays = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Customers", x => x.Id);
                    table.CheckConstraint("CK_Customer_PaymentTermsDays", "\"PaymentTermsDays\" BETWEEN 0 AND 3650");
                    table.ForeignKey(
                        name: "FK_Customers_Accounts_ReceivableAccountId",
                        column: x => x.ReceivableAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Suppliers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SupplierCode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ContactPerson = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    Phone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    TaxIdentificationNumber = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    PayableAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    PaymentTermsDays = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Suppliers", x => x.Id);
                    table.CheckConstraint("CK_Supplier_PaymentTermsDays", "\"PaymentTermsDays\" BETWEEN 0 AND 3650");
                    table.ForeignKey(
                        name: "FK_Suppliers_Accounts_PayableAccountId",
                        column: x => x.PayableAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Receivables",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ReceivableNumber = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionDate = table.Column<DateOnly>(type: "date", nullable: false),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ReferenceNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    OriginalAmount = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    OutstandingAmount = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ReceivableAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    CounterpartAccountId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_Receivables", x => x.Id);
                    table.CheckConstraint("CK_Receivable_Draft", "\"Status\" <> 0 OR (\"JournalEntryId\" IS NULL AND \"OutstandingAmount\" = \"OriginalAmount\")");
                    table.CheckConstraint("CK_Receivable_DueDate", "\"DueDate\" >= \"TransactionDate\"");
                    table.CheckConstraint("CK_Receivable_Open", "\"Status\" <> 1 OR \"OutstandingAmount\" = \"OriginalAmount\"");
                    table.CheckConstraint("CK_Receivable_OriginalAmount", "\"OriginalAmount\" > 0");
                    table.CheckConstraint("CK_Receivable_Outstanding", "\"OutstandingAmount\" >= 0");
                    table.CheckConstraint("CK_Receivable_Paid", "\"Status\" <> 3 OR \"OutstandingAmount\" = 0");
                    table.CheckConstraint("CK_Receivable_Partial", "\"Status\" <> 2 OR (\"OutstandingAmount\" > 0 AND \"OutstandingAmount\" < \"OriginalAmount\")");
                    table.CheckConstraint("CK_Receivable_Posted", "\"Status\" NOT IN (1,2,3) OR (\"JournalEntryId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_Receivable_Reversed", "\"Status\" <> 4 OR (\"JournalEntryId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL AND \"ReversedAt\" IS NOT NULL AND \"OutstandingAmount\" = 0)");
                    table.CheckConstraint("CK_Receivable_Status", "\"Status\" BETWEEN 0 AND 4");
                    table.ForeignKey(
                        name: "FK_Receivables_Accounts_CounterpartAccountId",
                        column: x => x.CounterpartAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Receivables_Accounts_ReceivableAccountId",
                        column: x => x.ReceivableAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Receivables_AspNetUsers_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Receivables_AspNetUsers_PostedBy",
                        column: x => x.PostedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Receivables_AspNetUsers_ReversedBy",
                        column: x => x.ReversedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Receivables_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Receivables_JournalEntries_JournalEntryId",
                        column: x => x.JournalEntryId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Payables",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PayableNumber = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SupplierId = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionDate = table.Column<DateOnly>(type: "date", nullable: false),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ReferenceNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    OriginalAmount = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    OutstandingAmount = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    PayableAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    CounterpartAccountId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_Payables", x => x.Id);
                    table.CheckConstraint("CK_Payable_Draft", "\"Status\" <> 0 OR (\"JournalEntryId\" IS NULL AND \"OutstandingAmount\" = \"OriginalAmount\")");
                    table.CheckConstraint("CK_Payable_DueDate", "\"DueDate\" >= \"TransactionDate\"");
                    table.CheckConstraint("CK_Payable_Open", "\"Status\" <> 1 OR \"OutstandingAmount\" = \"OriginalAmount\"");
                    table.CheckConstraint("CK_Payable_OriginalAmount", "\"OriginalAmount\" > 0");
                    table.CheckConstraint("CK_Payable_Outstanding", "\"OutstandingAmount\" >= 0");
                    table.CheckConstraint("CK_Payable_Paid", "\"Status\" <> 3 OR \"OutstandingAmount\" = 0");
                    table.CheckConstraint("CK_Payable_Partial", "\"Status\" <> 2 OR (\"OutstandingAmount\" > 0 AND \"OutstandingAmount\" < \"OriginalAmount\")");
                    table.CheckConstraint("CK_Payable_Posted", "\"Status\" NOT IN (1,2,3) OR (\"JournalEntryId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_Payable_Reversed", "\"Status\" <> 4 OR (\"JournalEntryId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL AND \"ReversedAt\" IS NOT NULL AND \"OutstandingAmount\" = 0)");
                    table.CheckConstraint("CK_Payable_Status", "\"Status\" BETWEEN 0 AND 4");
                    table.ForeignKey(
                        name: "FK_Payables_Accounts_CounterpartAccountId",
                        column: x => x.CounterpartAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payables_Accounts_PayableAccountId",
                        column: x => x.PayableAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payables_AspNetUsers_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Payables_AspNetUsers_PostedBy",
                        column: x => x.PostedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Payables_AspNetUsers_ReversedBy",
                        column: x => x.ReversedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Payables_JournalEntries_JournalEntryId",
                        column: x => x.JournalEntryId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payables_Suppliers_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Suppliers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentAllocations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PaymentKind = table.Column<int>(type: "integer", nullable: false),
                    CashTransactionId = table.Column<Guid>(type: "uuid", nullable: true),
                    BankTransactionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: true),
                    SupplierId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReceivableId = table.Column<Guid>(type: "uuid", nullable: true),
                    PayableId = table.Column<Guid>(type: "uuid", nullable: true),
                    Amount = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    AllocationDate = table.Column<DateOnly>(type: "date", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentAllocations", x => x.Id);
                    table.CheckConstraint("CK_PaymentAllocation_Amount", "\"Amount\" > 0");
                    table.CheckConstraint("CK_PaymentAllocation_Payment", "(\"PaymentKind\" = 0 AND \"CashTransactionId\" IS NOT NULL AND \"BankTransactionId\" IS NULL) OR (\"PaymentKind\" = 1 AND \"BankTransactionId\" IS NOT NULL AND \"CashTransactionId\" IS NULL)");
                    table.CheckConstraint("CK_PaymentAllocation_Subject", "(\"ReceivableId\" IS NOT NULL AND \"CustomerId\" IS NOT NULL AND \"PayableId\" IS NULL AND \"SupplierId\" IS NULL) OR (\"PayableId\" IS NOT NULL AND \"SupplierId\" IS NOT NULL AND \"ReceivableId\" IS NULL AND \"CustomerId\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_PaymentAllocations_AspNetUsers_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_PaymentAllocations_BankTransactions_BankTransactionId",
                        column: x => x.BankTransactionId,
                        principalTable: "BankTransactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentAllocations_CashTransactions_CashTransactionId",
                        column: x => x.CashTransactionId,
                        principalTable: "CashTransactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentAllocations_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentAllocations_Payables_PayableId",
                        column: x => x.PayableId,
                        principalTable: "Payables",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentAllocations_Receivables_ReceivableId",
                        column: x => x.ReceivableId,
                        principalTable: "Receivables",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentAllocations_Suppliers_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Suppliers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Customers_CustomerCode",
                table: "Customers",
                column: "CustomerCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Customers_Name",
                table: "Customers",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_ReceivableAccountId",
                table: "Customers",
                column: "ReceivableAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_Payables_CounterpartAccountId",
                table: "Payables",
                column: "CounterpartAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_Payables_CreatedBy",
                table: "Payables",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_Payables_DueDate",
                table: "Payables",
                column: "DueDate");

            migrationBuilder.CreateIndex(
                name: "IX_Payables_JournalEntryId",
                table: "Payables",
                column: "JournalEntryId",
                unique: true,
                filter: "\"JournalEntryId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Payables_PayableAccountId",
                table: "Payables",
                column: "PayableAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_Payables_PayableNumber",
                table: "Payables",
                column: "PayableNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Payables_PostedBy",
                table: "Payables",
                column: "PostedBy");

            migrationBuilder.CreateIndex(
                name: "IX_Payables_ReversedBy",
                table: "Payables",
                column: "ReversedBy");

            migrationBuilder.CreateIndex(
                name: "IX_Payables_Status",
                table: "Payables",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_Payables_SupplierId_TransactionDate",
                table: "Payables",
                columns: new[] { "SupplierId", "TransactionDate" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAllocations_BankTransactionId_PayableId",
                table: "PaymentAllocations",
                columns: new[] { "BankTransactionId", "PayableId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAllocations_BankTransactionId_ReceivableId",
                table: "PaymentAllocations",
                columns: new[] { "BankTransactionId", "ReceivableId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAllocations_CashTransactionId_PayableId",
                table: "PaymentAllocations",
                columns: new[] { "CashTransactionId", "PayableId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAllocations_CashTransactionId_ReceivableId",
                table: "PaymentAllocations",
                columns: new[] { "CashTransactionId", "ReceivableId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAllocations_CreatedBy",
                table: "PaymentAllocations",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAllocations_CustomerId",
                table: "PaymentAllocations",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAllocations_PayableId",
                table: "PaymentAllocations",
                column: "PayableId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAllocations_ReceivableId",
                table: "PaymentAllocations",
                column: "ReceivableId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAllocations_SupplierId",
                table: "PaymentAllocations",
                column: "SupplierId");

            migrationBuilder.CreateIndex(
                name: "IX_Receivables_CounterpartAccountId",
                table: "Receivables",
                column: "CounterpartAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_Receivables_CreatedBy",
                table: "Receivables",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_Receivables_CustomerId_TransactionDate",
                table: "Receivables",
                columns: new[] { "CustomerId", "TransactionDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Receivables_DueDate",
                table: "Receivables",
                column: "DueDate");

            migrationBuilder.CreateIndex(
                name: "IX_Receivables_JournalEntryId",
                table: "Receivables",
                column: "JournalEntryId",
                unique: true,
                filter: "\"JournalEntryId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Receivables_PostedBy",
                table: "Receivables",
                column: "PostedBy");

            migrationBuilder.CreateIndex(
                name: "IX_Receivables_ReceivableAccountId",
                table: "Receivables",
                column: "ReceivableAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_Receivables_ReceivableNumber",
                table: "Receivables",
                column: "ReceivableNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Receivables_ReversedBy",
                table: "Receivables",
                column: "ReversedBy");

            migrationBuilder.CreateIndex(
                name: "IX_Receivables_Status",
                table: "Receivables",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_Suppliers_Name",
                table: "Suppliers",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_Suppliers_PayableAccountId",
                table: "Suppliers",
                column: "PayableAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_Suppliers_SupplierCode",
                table: "Suppliers",
                column: "SupplierCode",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PaymentAllocations");

            migrationBuilder.DropTable(
                name: "Payables");

            migrationBuilder.DropTable(
                name: "Receivables");

            migrationBuilder.DropTable(
                name: "Suppliers");

            migrationBuilder.DropTable(
                name: "Customers");
        }
    }
}
