using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finora.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSalesPurchaseInvoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PurchaseInvoices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    InvoiceNumber = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SupplierId = table.Column<Guid>(type: "uuid", nullable: false),
                    SupplierInvoiceReference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    InvoiceDate = table.Column<DateOnly>(type: "date", nullable: false),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ReferenceNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Subtotal = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    DiscountAmount = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    TotalAmount = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    PayableAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    PayableId = table.Column<Guid>(type: "uuid", nullable: true),
                    JournalEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReversalJournalId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_PurchaseInvoices", x => x.Id);
                    table.CheckConstraint("CK_PurchaseInvoices_Draft", "\"Status\" <> 0 OR (\"PayableId\" IS NULL AND \"JournalEntryId\" IS NULL AND \"ReversalJournalId\" IS NULL AND \"PostedAt\" IS NULL AND \"ReversedAt\" IS NULL)");
                    table.CheckConstraint("CK_PurchaseInvoices_DueDate", "\"DueDate\" >= \"InvoiceDate\"");
                    table.CheckConstraint("CK_PurchaseInvoices_Money", "\"Subtotal\" > 0 AND \"DiscountAmount\" >= 0 AND \"DiscountAmount\" <= \"Subtotal\" AND \"TotalAmount\" = \"Subtotal\" - \"DiscountAmount\" AND \"TotalAmount\" > 0");
                    table.CheckConstraint("CK_PurchaseInvoices_Posted", "\"Status\" <> 1 OR (\"PayableId\" IS NOT NULL AND \"JournalEntryId\" IS NOT NULL AND \"ReversalJournalId\" IS NULL AND \"PostedAt\" IS NOT NULL AND \"ReversedAt\" IS NULL)");
                    table.CheckConstraint("CK_PurchaseInvoices_Reversed", "\"Status\" <> 2 OR (\"PayableId\" IS NOT NULL AND \"JournalEntryId\" IS NOT NULL AND \"ReversalJournalId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL AND \"ReversedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_PurchaseInvoices_Status", "\"Status\" BETWEEN 0 AND 2");
                    table.ForeignKey(
                        name: "FK_PurchaseInvoices_Accounts_PayableAccountId",
                        column: x => x.PayableAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseInvoices_AspNetUsers_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_PurchaseInvoices_AspNetUsers_PostedBy",
                        column: x => x.PostedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_PurchaseInvoices_AspNetUsers_ReversedBy",
                        column: x => x.ReversedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_PurchaseInvoices_JournalEntries_JournalEntryId",
                        column: x => x.JournalEntryId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseInvoices_JournalEntries_ReversalJournalId",
                        column: x => x.ReversalJournalId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseInvoices_Payables_PayableId",
                        column: x => x.PayableId,
                        principalTable: "Payables",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseInvoices_Suppliers_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Suppliers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SalesInvoices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    InvoiceNumber = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvoiceDate = table.Column<DateOnly>(type: "date", nullable: false),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ReferenceNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Subtotal = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    DiscountAmount = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    TotalAmount = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ReceivableAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReceivableId = table.Column<Guid>(type: "uuid", nullable: true),
                    JournalEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReversalJournalId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_SalesInvoices", x => x.Id);
                    table.CheckConstraint("CK_SalesInvoices_Draft", "\"Status\" <> 0 OR (\"ReceivableId\" IS NULL AND \"JournalEntryId\" IS NULL AND \"ReversalJournalId\" IS NULL AND \"PostedAt\" IS NULL AND \"ReversedAt\" IS NULL)");
                    table.CheckConstraint("CK_SalesInvoices_DueDate", "\"DueDate\" >= \"InvoiceDate\"");
                    table.CheckConstraint("CK_SalesInvoices_Money", "\"Subtotal\" > 0 AND \"DiscountAmount\" >= 0 AND \"DiscountAmount\" <= \"Subtotal\" AND \"TotalAmount\" = \"Subtotal\" - \"DiscountAmount\" AND \"TotalAmount\" > 0");
                    table.CheckConstraint("CK_SalesInvoices_Posted", "\"Status\" <> 1 OR (\"ReceivableId\" IS NOT NULL AND \"JournalEntryId\" IS NOT NULL AND \"ReversalJournalId\" IS NULL AND \"PostedAt\" IS NOT NULL AND \"ReversedAt\" IS NULL)");
                    table.CheckConstraint("CK_SalesInvoices_Reversed", "\"Status\" <> 2 OR (\"ReceivableId\" IS NOT NULL AND \"JournalEntryId\" IS NOT NULL AND \"ReversalJournalId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL AND \"ReversedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_SalesInvoices_Status", "\"Status\" BETWEEN 0 AND 2");
                    table.ForeignKey(
                        name: "FK_SalesInvoices_Accounts_ReceivableAccountId",
                        column: x => x.ReceivableAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesInvoices_AspNetUsers_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_SalesInvoices_AspNetUsers_PostedBy",
                        column: x => x.PostedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_SalesInvoices_AspNetUsers_ReversedBy",
                        column: x => x.ReversedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_SalesInvoices_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesInvoices_JournalEntries_JournalEntryId",
                        column: x => x.JournalEntryId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesInvoices_JournalEntries_ReversalJournalId",
                        column: x => x.ReversalJournalId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesInvoices_Receivables_ReceivableId",
                        column: x => x.ReceivableId,
                        principalTable: "Receivables",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PurchaseInvoiceLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PurchaseInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    LineNumber = table.Column<int>(type: "integer", nullable: false),
                    Description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Unit = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    UnitPrice = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    DiscountAmount = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    LineTotal = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PurchaseInvoiceLines", x => x.Id);
                    table.CheckConstraint("CK_PurchaseInvoiceLines_Discount", "\"DiscountAmount\" >= 0 AND \"DiscountAmount\" <= \"Quantity\" * \"UnitPrice\"");
                    table.CheckConstraint("CK_PurchaseInvoiceLines_LineNumber", "\"LineNumber\" >= 1");
                    table.CheckConstraint("CK_PurchaseInvoiceLines_LineTotal", "\"LineTotal\" > 0");
                    table.CheckConstraint("CK_PurchaseInvoiceLines_Quantity", "\"Quantity\" > 0");
                    table.CheckConstraint("CK_PurchaseInvoiceLines_UnitPrice", "\"UnitPrice\" >= 0");
                    table.ForeignKey(
                        name: "FK_PurchaseInvoiceLines_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseInvoiceLines_PurchaseInvoices_PurchaseInvoiceId",
                        column: x => x.PurchaseInvoiceId,
                        principalTable: "PurchaseInvoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SalesInvoiceLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    LineNumber = table.Column<int>(type: "integer", nullable: false),
                    Description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Unit = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    UnitPrice = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    DiscountAmount = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    LineTotal = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    RevenueAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesInvoiceLines", x => x.Id);
                    table.CheckConstraint("CK_SalesInvoiceLines_Discount", "\"DiscountAmount\" >= 0 AND \"DiscountAmount\" <= \"Quantity\" * \"UnitPrice\"");
                    table.CheckConstraint("CK_SalesInvoiceLines_LineNumber", "\"LineNumber\" >= 1");
                    table.CheckConstraint("CK_SalesInvoiceLines_LineTotal", "\"LineTotal\" > 0");
                    table.CheckConstraint("CK_SalesInvoiceLines_Quantity", "\"Quantity\" > 0");
                    table.CheckConstraint("CK_SalesInvoiceLines_UnitPrice", "\"UnitPrice\" >= 0");
                    table.ForeignKey(
                        name: "FK_SalesInvoiceLines_Accounts_RevenueAccountId",
                        column: x => x.RevenueAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesInvoiceLines_SalesInvoices_SalesInvoiceId",
                        column: x => x.SalesInvoiceId,
                        principalTable: "SalesInvoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoiceLines_AccountId",
                table: "PurchaseInvoiceLines",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoiceLines_PurchaseInvoiceId_LineNumber",
                table: "PurchaseInvoiceLines",
                columns: new[] { "PurchaseInvoiceId", "LineNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_CreatedBy",
                table: "PurchaseInvoices",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_InvoiceDate",
                table: "PurchaseInvoices",
                column: "InvoiceDate");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_InvoiceNumber",
                table: "PurchaseInvoices",
                column: "InvoiceNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_JournalEntryId",
                table: "PurchaseInvoices",
                column: "JournalEntryId",
                unique: true,
                filter: "\"JournalEntryId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_PayableAccountId",
                table: "PurchaseInvoices",
                column: "PayableAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_PayableId",
                table: "PurchaseInvoices",
                column: "PayableId",
                unique: true,
                filter: "\"PayableId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_PostedBy",
                table: "PurchaseInvoices",
                column: "PostedBy");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_ReversalJournalId",
                table: "PurchaseInvoices",
                column: "ReversalJournalId",
                unique: true,
                filter: "\"ReversalJournalId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_ReversedBy",
                table: "PurchaseInvoices",
                column: "ReversedBy");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_Status",
                table: "PurchaseInvoices",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_SupplierId_InvoiceDate",
                table: "PurchaseInvoices",
                columns: new[] { "SupplierId", "InvoiceDate" });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_SupplierId_SupplierInvoiceReference",
                table: "PurchaseInvoices",
                columns: new[] { "SupplierId", "SupplierInvoiceReference" },
                unique: true,
                filter: "\"SupplierInvoiceReference\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_SupplierInvoiceReference",
                table: "PurchaseInvoices",
                column: "SupplierInvoiceReference");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoiceLines_RevenueAccountId",
                table: "SalesInvoiceLines",
                column: "RevenueAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoiceLines_SalesInvoiceId_LineNumber",
                table: "SalesInvoiceLines",
                columns: new[] { "SalesInvoiceId", "LineNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_CreatedBy",
                table: "SalesInvoices",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_CustomerId_InvoiceDate",
                table: "SalesInvoices",
                columns: new[] { "CustomerId", "InvoiceDate" });

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_InvoiceDate",
                table: "SalesInvoices",
                column: "InvoiceDate");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_InvoiceNumber",
                table: "SalesInvoices",
                column: "InvoiceNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_JournalEntryId",
                table: "SalesInvoices",
                column: "JournalEntryId",
                unique: true,
                filter: "\"JournalEntryId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_PostedBy",
                table: "SalesInvoices",
                column: "PostedBy");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_ReceivableAccountId",
                table: "SalesInvoices",
                column: "ReceivableAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_ReceivableId",
                table: "SalesInvoices",
                column: "ReceivableId",
                unique: true,
                filter: "\"ReceivableId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_ReversalJournalId",
                table: "SalesInvoices",
                column: "ReversalJournalId",
                unique: true,
                filter: "\"ReversalJournalId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_ReversedBy",
                table: "SalesInvoices",
                column: "ReversedBy");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_Status",
                table: "SalesInvoices",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PurchaseInvoiceLines");

            migrationBuilder.DropTable(
                name: "SalesInvoiceLines");

            migrationBuilder.DropTable(
                name: "PurchaseInvoices");

            migrationBuilder.DropTable(
                name: "SalesInvoices");
        }
    }
}
