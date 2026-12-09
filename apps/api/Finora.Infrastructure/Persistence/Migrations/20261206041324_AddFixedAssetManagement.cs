using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finora.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFixedAssetManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FixedAssetCategories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CategoryCode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CategoryName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    AssetAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccumulatedDepreciationAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    DepreciationExpenseAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    GainOnDisposalAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    LossOnDisposalAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    DefaultUsefulLifeMonths = table.Column<int>(type: "integer", nullable: false),
                    DefaultDepreciationMethod = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FixedAssetCategories", x => x.Id);
                    table.CheckConstraint("CK_FixedAssetCategories_Method", "\"DefaultDepreciationMethod\" IN (0)");
                    table.CheckConstraint("CK_FixedAssetCategories_UsefulLife", "\"DefaultUsefulLifeMonths\" > 0");
                    table.ForeignKey(
                        name: "FK_FixedAssetCategories_Accounts_AccumulatedDepreciationAccoun~",
                        column: x => x.AccumulatedDepreciationAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssetCategories_Accounts_AssetAccountId",
                        column: x => x.AssetAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssetCategories_Accounts_DepreciationExpenseAccountId",
                        column: x => x.DepreciationExpenseAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssetCategories_Accounts_GainOnDisposalAccountId",
                        column: x => x.GainOnDisposalAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssetCategories_Accounts_LossOnDisposalAccountId",
                        column: x => x.LossOnDisposalAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FixedAssets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AssetCode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    AssetName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CategoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    AcquisitionDate = table.Column<DateOnly>(type: "date", nullable: false),
                    CapitalizationDate = table.Column<DateOnly>(type: "date", nullable: true),
                    AcquisitionCost = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    ResidualValue = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    UsefulLifeMonths = table.Column<int>(type: "integer", nullable: false),
                    DepreciationMethod = table.Column<int>(type: "integer", nullable: false),
                    AssetAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccumulatedDepreciationAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    DepreciationExpenseAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    GainOnDisposalAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    LossOnDisposalAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    Location = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SupplierReference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SourceType = table.Column<int>(type: "integer", nullable: false),
                    PurchaseInvoiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    PurchaseInvoiceLineId = table.Column<Guid>(type: "uuid", nullable: true),
                    CapitalizationCounterpartAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    CapitalizationJournalId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReversalJournalId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CapitalizedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ReversedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CapitalizedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReversedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FixedAssets", x => x.Id);
                    table.CheckConstraint("CK_FixedAssets_Capitalized", "\"Status\" NOT IN (1, 2, 3) OR (\"CapitalizationDate\" IS NOT NULL AND \"CapitalizationJournalId\" IS NOT NULL AND \"CapitalizedAt\" IS NOT NULL AND \"ReversalJournalId\" IS NULL AND \"ReversedAt\" IS NULL)");
                    table.CheckConstraint("CK_FixedAssets_Date", "\"CapitalizationDate\" IS NULL OR \"CapitalizationDate\" >= \"AcquisitionDate\"");
                    table.CheckConstraint("CK_FixedAssets_Draft", "\"Status\" <> 0 OR (\"CapitalizationDate\" IS NULL AND \"CapitalizationJournalId\" IS NULL AND \"CapitalizedAt\" IS NULL AND \"ReversalJournalId\" IS NULL AND \"ReversedAt\" IS NULL)");
                    table.CheckConstraint("CK_FixedAssets_Method", "\"DepreciationMethod\" IN (0)");
                    table.CheckConstraint("CK_FixedAssets_Money", "\"AcquisitionCost\" > 0 AND \"ResidualValue\" >= 0 AND \"ResidualValue\" <= \"AcquisitionCost\"");
                    table.CheckConstraint("CK_FixedAssets_Reversed", "\"Status\" <> 4 OR (\"CapitalizationDate\" IS NOT NULL AND \"CapitalizationJournalId\" IS NOT NULL AND \"CapitalizedAt\" IS NOT NULL AND \"ReversalJournalId\" IS NOT NULL AND \"ReversedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_FixedAssets_Source", "(\"SourceType\" = 0 AND \"PurchaseInvoiceId\" IS NULL AND \"PurchaseInvoiceLineId\" IS NULL) OR (\"SourceType\" = 1 AND \"PurchaseInvoiceId\" IS NOT NULL AND \"PurchaseInvoiceLineId\" IS NOT NULL)");
                    table.CheckConstraint("CK_FixedAssets_Status", "\"Status\" BETWEEN 0 AND 4");
                    table.CheckConstraint("CK_FixedAssets_UsefulLife", "\"UsefulLifeMonths\" > 0");
                    table.ForeignKey(
                        name: "FK_FixedAssets_Accounts_AccumulatedDepreciationAccountId",
                        column: x => x.AccumulatedDepreciationAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssets_Accounts_AssetAccountId",
                        column: x => x.AssetAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssets_Accounts_CapitalizationCounterpartAccountId",
                        column: x => x.CapitalizationCounterpartAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssets_Accounts_DepreciationExpenseAccountId",
                        column: x => x.DepreciationExpenseAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssets_Accounts_GainOnDisposalAccountId",
                        column: x => x.GainOnDisposalAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssets_Accounts_LossOnDisposalAccountId",
                        column: x => x.LossOnDisposalAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssets_AspNetUsers_CapitalizedBy",
                        column: x => x.CapitalizedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_FixedAssets_AspNetUsers_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_FixedAssets_AspNetUsers_ReversedBy",
                        column: x => x.ReversedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_FixedAssets_FixedAssetCategories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "FixedAssetCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssets_JournalEntries_CapitalizationJournalId",
                        column: x => x.CapitalizationJournalId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssets_JournalEntries_ReversalJournalId",
                        column: x => x.ReversalJournalId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssets_PurchaseInvoiceLines_PurchaseInvoiceLineId",
                        column: x => x.PurchaseInvoiceLineId,
                        principalTable: "PurchaseInvoiceLines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssets_PurchaseInvoices_PurchaseInvoiceId",
                        column: x => x.PurchaseInvoiceId,
                        principalTable: "PurchaseInvoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DepreciationSchedules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    PeriodYear = table.Column<int>(type: "integer", nullable: false),
                    PeriodMonth = table.Column<int>(type: "integer", nullable: false),
                    PeriodDate = table.Column<DateOnly>(type: "date", nullable: false),
                    OpeningBookValue = table.Column<decimal>(type: "numeric", nullable: false),
                    DepreciationAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    AccumulatedDepreciation = table.Column<decimal>(type: "numeric", nullable: false),
                    ClosingBookValue = table.Column<decimal>(type: "numeric", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    JournalEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                    PostedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    PostedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DepreciationSchedules", x => x.Id);
                    table.CheckConstraint("CK_DepreciationSchedules_BookValue", "\"OpeningBookValue\" = \"ClosingBookValue\" + \"DepreciationAmount\"");
                    table.CheckConstraint("CK_DepreciationSchedules_Money", "\"OpeningBookValue\" >= 0 AND \"DepreciationAmount\" >= 0 AND \"AccumulatedDepreciation\" >= 0 AND \"ClosingBookValue\" >= 0");
                    table.CheckConstraint("CK_DepreciationSchedules_Period", "\"PeriodYear\" BETWEEN 1900 AND 9998 AND \"PeriodMonth\" BETWEEN 1 AND 12");
                    table.CheckConstraint("CK_DepreciationSchedules_PostedMetadata", "\"Status\" <> 1 OR (\"JournalEntryId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL AND \"PostedBy\" IS NOT NULL)");
                    table.CheckConstraint("CK_DepreciationSchedules_Status", "\"Status\" BETWEEN 0 AND 1");
                    table.CheckConstraint("CK_DepreciationSchedules_UnpostedMetadata", "\"Status\" <> 0 OR (\"JournalEntryId\" IS NULL AND \"PostedAt\" IS NULL AND \"PostedBy\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_DepreciationSchedules_AspNetUsers_PostedBy",
                        column: x => x.PostedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_DepreciationSchedules_FixedAssets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "FixedAssets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DepreciationSchedules_JournalEntries_JournalEntryId",
                        column: x => x.JournalEntryId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FixedAssetDisposals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    DisposalDate = table.Column<DateOnly>(type: "date", nullable: false),
                    DisposalType = table.Column<int>(type: "integer", nullable: false),
                    Proceeds = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    AccumulatedDepreciation = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    NetBookValue = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    GainLoss = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    ProceedsAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    GainOnDisposalAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    LossOnDisposalAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    JournalEntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    DisposedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DisposedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FixedAssetDisposals", x => x.Id);
                    table.CheckConstraint("CK_FixedAssetDisposals_GainLoss", "\"GainLoss\" = \"Proceeds\" - \"NetBookValue\"");
                    table.CheckConstraint("CK_FixedAssetDisposals_Money", "\"Proceeds\" >= 0 AND \"AccumulatedDepreciation\" >= 0 AND \"NetBookValue\" >= 0");
                    table.CheckConstraint("CK_FixedAssetDisposals_Type", "\"DisposalType\" BETWEEN 0 AND 2");
                    table.ForeignKey(
                        name: "FK_FixedAssetDisposals_Accounts_GainOnDisposalAccountId",
                        column: x => x.GainOnDisposalAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssetDisposals_Accounts_LossOnDisposalAccountId",
                        column: x => x.LossOnDisposalAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssetDisposals_Accounts_ProceedsAccountId",
                        column: x => x.ProceedsAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssetDisposals_AspNetUsers_DisposedBy",
                        column: x => x.DisposedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_FixedAssetDisposals_FixedAssets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "FixedAssets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FixedAssetDisposals_JournalEntries_JournalEntryId",
                        column: x => x.JournalEntryId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DepreciationSchedules_AssetId_PeriodYear_PeriodMonth",
                table: "DepreciationSchedules",
                columns: new[] { "AssetId", "PeriodYear", "PeriodMonth" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DepreciationSchedules_JournalEntryId",
                table: "DepreciationSchedules",
                column: "JournalEntryId",
                unique: true,
                filter: "\"JournalEntryId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DepreciationSchedules_PeriodDate",
                table: "DepreciationSchedules",
                column: "PeriodDate");

            migrationBuilder.CreateIndex(
                name: "IX_DepreciationSchedules_PostedBy",
                table: "DepreciationSchedules",
                column: "PostedBy");

            migrationBuilder.CreateIndex(
                name: "IX_DepreciationSchedules_Status_PeriodYear_PeriodMonth",
                table: "DepreciationSchedules",
                columns: new[] { "Status", "PeriodYear", "PeriodMonth" });

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssetCategories_AccumulatedDepreciationAccountId",
                table: "FixedAssetCategories",
                column: "AccumulatedDepreciationAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssetCategories_AssetAccountId",
                table: "FixedAssetCategories",
                column: "AssetAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssetCategories_CategoryCode",
                table: "FixedAssetCategories",
                column: "CategoryCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssetCategories_DepreciationExpenseAccountId",
                table: "FixedAssetCategories",
                column: "DepreciationExpenseAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssetCategories_GainOnDisposalAccountId",
                table: "FixedAssetCategories",
                column: "GainOnDisposalAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssetCategories_IsActive_CategoryName",
                table: "FixedAssetCategories",
                columns: new[] { "IsActive", "CategoryName" });

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssetCategories_LossOnDisposalAccountId",
                table: "FixedAssetCategories",
                column: "LossOnDisposalAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssetDisposals_AssetId",
                table: "FixedAssetDisposals",
                column: "AssetId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssetDisposals_DisposalDate",
                table: "FixedAssetDisposals",
                column: "DisposalDate");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssetDisposals_DisposalType",
                table: "FixedAssetDisposals",
                column: "DisposalType");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssetDisposals_DisposedBy",
                table: "FixedAssetDisposals",
                column: "DisposedBy");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssetDisposals_GainOnDisposalAccountId",
                table: "FixedAssetDisposals",
                column: "GainOnDisposalAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssetDisposals_JournalEntryId",
                table: "FixedAssetDisposals",
                column: "JournalEntryId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssetDisposals_LossOnDisposalAccountId",
                table: "FixedAssetDisposals",
                column: "LossOnDisposalAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssetDisposals_ProceedsAccountId",
                table: "FixedAssetDisposals",
                column: "ProceedsAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_AccumulatedDepreciationAccountId",
                table: "FixedAssets",
                column: "AccumulatedDepreciationAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_AssetAccountId",
                table: "FixedAssets",
                column: "AssetAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_AssetCode",
                table: "FixedAssets",
                column: "AssetCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_CapitalizationCounterpartAccountId",
                table: "FixedAssets",
                column: "CapitalizationCounterpartAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_CapitalizationDate",
                table: "FixedAssets",
                column: "CapitalizationDate");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_CapitalizationJournalId",
                table: "FixedAssets",
                column: "CapitalizationJournalId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_CapitalizedBy",
                table: "FixedAssets",
                column: "CapitalizedBy");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_CategoryId_Status",
                table: "FixedAssets",
                columns: new[] { "CategoryId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_CreatedBy",
                table: "FixedAssets",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_DepreciationExpenseAccountId",
                table: "FixedAssets",
                column: "DepreciationExpenseAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_GainOnDisposalAccountId",
                table: "FixedAssets",
                column: "GainOnDisposalAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_LossOnDisposalAccountId",
                table: "FixedAssets",
                column: "LossOnDisposalAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_PurchaseInvoiceId",
                table: "FixedAssets",
                column: "PurchaseInvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_PurchaseInvoiceLineId",
                table: "FixedAssets",
                column: "PurchaseInvoiceLineId");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_ReversalJournalId",
                table: "FixedAssets",
                column: "ReversalJournalId",
                unique: true,
                filter: "\"ReversalJournalId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_ReversedBy",
                table: "FixedAssets",
                column: "ReversedBy");

            migrationBuilder.CreateIndex(
                name: "IX_FixedAssets_Status_AcquisitionDate",
                table: "FixedAssets",
                columns: new[] { "Status", "AcquisitionDate" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DepreciationSchedules");

            migrationBuilder.DropTable(
                name: "FixedAssetDisposals");

            migrationBuilder.DropTable(
                name: "FixedAssets");

            migrationBuilder.DropTable(
                name: "FixedAssetCategories");
        }
    }
}
