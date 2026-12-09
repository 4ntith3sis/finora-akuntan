using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finora.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Phase10PeriodEnd : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PeriodEndAdjustments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FiscalPeriodId = table.Column<Guid>(type: "uuid", nullable: false),
                    JournalEntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PeriodEndAdjustments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PeriodEndAdjustments_AspNetUsers_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_PeriodEndAdjustments_FiscalPeriods_FiscalPeriodId",
                        column: x => x.FiscalPeriodId,
                        principalTable: "FiscalPeriods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PeriodEndAdjustments_JournalEntries_JournalEntryId",
                        column: x => x.JournalEntryId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PeriodEndClosings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FiscalPeriodId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClosingType = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    FinalValidationId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClosingJournalId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReversalJournalId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClosedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReopenedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ReopenedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReopenReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PeriodEndClosings", x => x.Id);
                    table.CheckConstraint("CK_PeriodEndClosings_Active", "(\"Status\" = 0 AND \"IsActive\" AND \"ReopenedAt\" IS NULL) OR (\"Status\" = 1 AND NOT \"IsActive\" AND \"ReopenedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_PeriodEndClosings_ClosedAt", "\"ClosedAt\" IS NOT NULL");
                    table.CheckConstraint("CK_PeriodEndClosings_ReopenReason", "\"Status\" <> 1 OR \"ReopenReason\" IS NOT NULL");
                    table.CheckConstraint("CK_PeriodEndClosings_Status", "\"Status\" IN (0, 1)");
                    table.CheckConstraint("CK_PeriodEndClosings_Type", "\"ClosingType\" IN (0, 1)");
                    table.ForeignKey(
                        name: "FK_PeriodEndClosings_AspNetUsers_ClosedBy",
                        column: x => x.ClosedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_PeriodEndClosings_AspNetUsers_ReopenedBy",
                        column: x => x.ReopenedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_PeriodEndClosings_FiscalPeriods_FiscalPeriodId",
                        column: x => x.FiscalPeriodId,
                        principalTable: "FiscalPeriods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PeriodEndClosings_JournalEntries_ClosingJournalId",
                        column: x => x.ClosingJournalId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PeriodEndClosings_JournalEntries_ReversalJournalId",
                        column: x => x.ReversalJournalId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PeriodEndValidations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FiscalPeriodId = table.Column<Guid>(type: "uuid", nullable: false),
                    IsYearEnd = table.Column<bool>(type: "boolean", nullable: false),
                    IsFinal = table.Column<bool>(type: "boolean", nullable: false),
                    OverallStatus = table.Column<int>(type: "integer", nullable: false),
                    PassedCount = table.Column<int>(type: "integer", nullable: false),
                    WarningCount = table.Column<int>(type: "integer", nullable: false),
                    FailedCount = table.Column<int>(type: "integer", nullable: false),
                    DataHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RunBy = table.Column<Guid>(type: "uuid", nullable: true),
                    RunAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PeriodEndValidations", x => x.Id);
                    table.CheckConstraint("CK_PeriodEndValidations_Counts", "\"PassedCount\" >= 0 AND \"WarningCount\" >= 0 AND \"FailedCount\" >= 0");
                    table.CheckConstraint("CK_PeriodEndValidations_Overall", "\"OverallStatus\" BETWEEN 0 AND 2");
                    table.ForeignKey(
                        name: "FK_PeriodEndValidations_AspNetUsers_RunBy",
                        column: x => x.RunBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_PeriodEndValidations_FiscalPeriods_FiscalPeriodId",
                        column: x => x.FiscalPeriodId,
                        principalTable: "FiscalPeriods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PeriodEndWorkflows",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FiscalPeriodId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    StartedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SubmittedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    SubmittedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ApprovedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ClosedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastValidationId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastValidationHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    LastValidatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PeriodEndWorkflows", x => x.Id);
                    table.CheckConstraint("CK_PeriodEndWorkflows_Status", "\"Status\" BETWEEN 0 AND 5");
                    table.ForeignKey(
                        name: "FK_PeriodEndWorkflows_AspNetUsers_ApprovedBy",
                        column: x => x.ApprovedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_PeriodEndWorkflows_AspNetUsers_ClosedBy",
                        column: x => x.ClosedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_PeriodEndWorkflows_AspNetUsers_StartedBy",
                        column: x => x.StartedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_PeriodEndWorkflows_AspNetUsers_SubmittedBy",
                        column: x => x.SubmittedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_PeriodEndWorkflows_FiscalPeriods_FiscalPeriodId",
                        column: x => x.FiscalPeriodId,
                        principalTable: "FiscalPeriods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "YearEndClosingSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RetainedEarningsAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_YearEndClosingSettings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_YearEndClosingSettings_Accounts_RetainedEarningsAccountId",
                        column: x => x.RetainedEarningsAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_YearEndClosingSettings_AspNetUsers_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_YearEndClosingSettings_AspNetUsers_UpdatedBy",
                        column: x => x.UpdatedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "PeriodEndChecklistResults",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ValidationId = table.Column<Guid>(type: "uuid", nullable: false),
                    AreaCode = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    AreaName = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    IsBlocker = table.Column<bool>(type: "boolean", nullable: false),
                    ActualValue = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ExpectedValue = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Difference = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: true),
                    Message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Reference = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    EvaluatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PeriodEndChecklistResults", x => x.Id);
                    table.CheckConstraint("CK_PeriodEndChecklistResults_Status", "\"Status\" BETWEEN 0 AND 3");
                    table.ForeignKey(
                        name: "FK_PeriodEndChecklistResults_PeriodEndValidations_ValidationId",
                        column: x => x.ValidationId,
                        principalTable: "PeriodEndValidations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndAdjustments_CreatedBy",
                table: "PeriodEndAdjustments",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndAdjustments_FiscalPeriodId",
                table: "PeriodEndAdjustments",
                column: "FiscalPeriodId");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndAdjustments_JournalEntryId",
                table: "PeriodEndAdjustments",
                column: "JournalEntryId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndChecklistResults_ValidationId_AreaCode",
                table: "PeriodEndChecklistResults",
                columns: new[] { "ValidationId", "AreaCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndChecklistResults_ValidationId_SortOrder",
                table: "PeriodEndChecklistResults",
                columns: new[] { "ValidationId", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndClosings_ClosedBy",
                table: "PeriodEndClosings",
                column: "ClosedBy");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndClosings_ClosingJournalId",
                table: "PeriodEndClosings",
                column: "ClosingJournalId",
                unique: true,
                filter: "\"ClosingJournalId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndClosings_FiscalPeriodId_ClosingType",
                table: "PeriodEndClosings",
                columns: new[] { "FiscalPeriodId", "ClosingType" },
                unique: true,
                filter: "\"IsActive\" = TRUE");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndClosings_FiscalPeriodId_ClosingType_ClosedAt",
                table: "PeriodEndClosings",
                columns: new[] { "FiscalPeriodId", "ClosingType", "ClosedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndClosings_ReopenedBy",
                table: "PeriodEndClosings",
                column: "ReopenedBy");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndClosings_ReversalJournalId",
                table: "PeriodEndClosings",
                column: "ReversalJournalId",
                unique: true,
                filter: "\"ReversalJournalId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndValidations_DataHash",
                table: "PeriodEndValidations",
                column: "DataHash");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndValidations_FiscalPeriodId_RunAt",
                table: "PeriodEndValidations",
                columns: new[] { "FiscalPeriodId", "RunAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndValidations_RunBy",
                table: "PeriodEndValidations",
                column: "RunBy");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndWorkflows_ApprovedBy",
                table: "PeriodEndWorkflows",
                column: "ApprovedBy");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndWorkflows_ClosedBy",
                table: "PeriodEndWorkflows",
                column: "ClosedBy");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndWorkflows_FiscalPeriodId",
                table: "PeriodEndWorkflows",
                column: "FiscalPeriodId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndWorkflows_StartedBy",
                table: "PeriodEndWorkflows",
                column: "StartedBy");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndWorkflows_Status",
                table: "PeriodEndWorkflows",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodEndWorkflows_SubmittedBy",
                table: "PeriodEndWorkflows",
                column: "SubmittedBy");

            migrationBuilder.CreateIndex(
                name: "IX_YearEndClosingSettings_CreatedBy",
                table: "YearEndClosingSettings",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_YearEndClosingSettings_RetainedEarningsAccountId",
                table: "YearEndClosingSettings",
                column: "RetainedEarningsAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_YearEndClosingSettings_UpdatedBy",
                table: "YearEndClosingSettings",
                column: "UpdatedBy");

            // Serialize posting terhadap penutupan: trigger mengunci baris FiscalPeriods yang
            // sama dengan lock transaksi penutupan, lalu menolak jurnal non-Draft pada periode
            // Closed. Dengan begitu race "posting membaca Open lalu close commit lebih dulu"
            // tidak dapat menyisipkan jurnal Posted ke periode yang sudah ditutup.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION finora_guard_posted_journal_period()
                RETURNS trigger AS $$
                DECLARE
                    period_status integer;
                BEGIN
                    IF NEW."Status" <> 0 THEN
                        SELECT "Status" INTO period_status
                        FROM "FiscalPeriods"
                        WHERE "Id" = NEW."FiscalPeriodId"
                        FOR UPDATE;
                        IF period_status IS NULL THEN
                            RAISE EXCEPTION 'Periode fiskal jurnal tidak ditemukan.';
                        END IF;
                        IF period_status <> 0 THEN
                            RAISE EXCEPTION 'Periode fiskal sudah ditutup; jurnal tidak dapat diposting.';
                        END IF;
                    END IF;
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;

                CREATE TRIGGER "TR_JournalEntries_GuardPostedPeriod"
                BEFORE INSERT OR UPDATE OF "Status", "FiscalPeriodId" ON "JournalEntries"
                FOR EACH ROW EXECUTE FUNCTION finora_guard_posted_journal_period();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS "TR_JournalEntries_GuardPostedPeriod" ON "JournalEntries";
                DROP FUNCTION IF EXISTS finora_guard_posted_journal_period();
                """);

            migrationBuilder.DropTable(
                name: "PeriodEndAdjustments");

            migrationBuilder.DropTable(
                name: "PeriodEndChecklistResults");

            migrationBuilder.DropTable(
                name: "PeriodEndClosings");

            migrationBuilder.DropTable(
                name: "PeriodEndWorkflows");

            migrationBuilder.DropTable(
                name: "YearEndClosingSettings");

            migrationBuilder.DropTable(
                name: "PeriodEndValidations");
        }
    }
}
