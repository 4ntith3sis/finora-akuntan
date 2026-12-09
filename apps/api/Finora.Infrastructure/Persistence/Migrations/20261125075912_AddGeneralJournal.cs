using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finora.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGeneralJournal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "JournalEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JournalNumber = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    JournalDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ReferenceNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    TotalDebit = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    TotalCredit = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    FiscalPeriodId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    PostedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    PostedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReversedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ReversedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReversalOfJournalId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JournalEntries", x => x.Id);
                    table.CheckConstraint("CK_JournalEntries_PostedBalanced", "\"Status\" <> 1 OR (\"TotalDebit\" > 0 AND \"TotalDebit\" = \"TotalCredit\" AND \"PostedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_JournalEntries_ReversedMetadata", "\"Status\" <> 2 OR \"ReversedAt\" IS NOT NULL");
                    table.CheckConstraint("CK_JournalEntries_Status", "\"Status\" BETWEEN 0 AND 2");
                    table.CheckConstraint("CK_JournalEntries_TotalsNonNegative", "\"TotalDebit\" >= 0 AND \"TotalCredit\" >= 0");
                    table.ForeignKey(
                        name: "FK_JournalEntries_AspNetUsers_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_JournalEntries_AspNetUsers_PostedBy",
                        column: x => x.PostedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_JournalEntries_AspNetUsers_ReversedBy",
                        column: x => x.ReversedBy,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_JournalEntries_FiscalPeriods_FiscalPeriodId",
                        column: x => x.FiscalPeriodId,
                        principalTable: "FiscalPeriods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_JournalEntries_JournalEntries_ReversalOfJournalId",
                        column: x => x.ReversalOfJournalId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "JournalSequences",
                columns: table => new
                {
                    Year = table.Column<int>(type: "integer", nullable: false),
                    LastNumber = table.Column<int>(type: "integer", precision: 10, scale: 0, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JournalSequences", x => x.Year);
                    table.CheckConstraint("CK_JournalSequences_LastNumber", "\"LastNumber\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "JournalLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JournalEntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Debit = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    Credit = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    LineNumber = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JournalLines", x => x.Id);
                    table.CheckConstraint("CK_JournalLines_LineNumberPositive", "\"LineNumber\" >= 1");
                    table.CheckConstraint("CK_JournalLines_NonNegative", "\"Debit\" >= 0 AND \"Credit\" >= 0");
                    table.CheckConstraint("CK_JournalLines_OneSide", "(\"Debit\" > 0 AND \"Credit\" = 0) OR (\"Credit\" > 0 AND \"Debit\" = 0)");
                    table.ForeignKey(
                        name: "FK_JournalLines_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_JournalLines_JournalEntries_JournalEntryId",
                        column: x => x.JournalEntryId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_CreatedBy",
                table: "JournalEntries",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_FiscalPeriodId",
                table: "JournalEntries",
                column: "FiscalPeriodId");

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_JournalDate",
                table: "JournalEntries",
                column: "JournalDate");

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_JournalNumber",
                table: "JournalEntries",
                column: "JournalNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_PostedBy",
                table: "JournalEntries",
                column: "PostedBy");

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_ReversalOfJournalId",
                table: "JournalEntries",
                column: "ReversalOfJournalId",
                unique: true,
                filter: "\"ReversalOfJournalId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_ReversedBy",
                table: "JournalEntries",
                column: "ReversedBy");

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_Status",
                table: "JournalEntries",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_JournalLines_AccountId",
                table: "JournalLines",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_JournalLines_JournalEntryId",
                table: "JournalLines",
                column: "JournalEntryId");

            migrationBuilder.CreateIndex(
                name: "IX_JournalLines_JournalEntryId_LineNumber",
                table: "JournalLines",
                columns: new[] { "JournalEntryId", "LineNumber" },
                unique: true);

            // Proteksi tingkat database: jurnal non-Draft tidak dapat dihapus secara fisik,
            // dan baris jurnal non-Draft tidak dapat diubah/dihapus langsung.
            migrationBuilder.Sql("""
                CREATE FUNCTION finora_protect_journal_entries() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF OLD."Status" <> 0 THEN
                    RAISE EXCEPTION 'Jurnal berstatus % tidak dapat dihapus secara fisik.', OLD."Status"
                      USING ERRCODE = '23514';
                  END IF;
                  RETURN OLD;
                END; $$;

                CREATE TRIGGER trg_journal_entries_protect
                BEFORE DELETE ON "JournalEntries"
                FOR EACH ROW EXECUTE FUNCTION finora_protect_journal_entries();

                CREATE FUNCTION finora_protect_journal_lines() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE parent_status integer;
                BEGIN
                  SELECT "Status" INTO parent_status FROM "JournalEntries" WHERE "Id" = OLD."JournalEntryId";
                  IF parent_status IS NOT NULL AND parent_status <> 0 THEN
                    RAISE EXCEPTION 'Baris jurnal berstatus % tidak dapat diubah atau dihapus.', parent_status
                      USING ERRCODE = '23514';
                  END IF;
                  IF TG_OP = 'DELETE' THEN
                    RETURN OLD;
                  END IF;
                  RETURN NEW;
                END; $$;

                CREATE TRIGGER trg_journal_lines_protect
                BEFORE DELETE OR UPDATE ON "JournalLines"
                FOR EACH ROW EXECUTE FUNCTION finora_protect_journal_lines();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS trg_journal_lines_protect ON "JournalLines";
                DROP FUNCTION IF EXISTS finora_protect_journal_lines();
                DROP TRIGGER IF EXISTS trg_journal_entries_protect ON "JournalEntries";
                DROP FUNCTION IF EXISTS finora_protect_journal_entries();
                """);

            migrationBuilder.DropTable(
                name: "JournalLines");

            migrationBuilder.DropTable(
                name: "JournalSequences");

            migrationBuilder.DropTable(
                name: "JournalEntries");
        }
    }
}
