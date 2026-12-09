# Database

PostgreSQL 17 Alpine runs through Compose using a named persistent volume and `pg_isready` health check. Host port defaults to 55433 because common local PostgreSQL services may occupy 5432; it is configurable. Credentials and the EF Core connection string are supplied through ignored `.env`; `.env.example` is a placeholder only.

`FinoraDbContext` and Npgsql are registered in Infrastructure. The initial model is intentionally empty: Phase 0 creates no business tables and applies no migration automatically. Create reviewed migrations in a later approved phase using `dotnet ef migrations add <Name> --project apps/api/Finora.Infrastructure --startup-project apps/api/Finora.API` after adding the EF design tooling. Keep identifiers conventionally PascalCase in C# and use reviewed PostgreSQL naming mapping when schema is introduced.

Back up local/development data with `pg_dump`; restore to a separate database before replacing anything. Never remove the named volume as a troubleshooting shortcut.
# Phase 1 schema (migration `20261123175541_InitialIdentityAndAudit`)

ASP.NET Core Identity persists users, roles, user-role links, claims, external logins, and tokens in the `AspNet*` tables using UUID keys. `AspNetUsers` extends Identity with `FullName`, `IsActive`, lifecycle UTC timestamps, and `LastLoginAt`; role membership is many-to-many with unique composite keys and foreign keys maintained by Identity.

`AuditLogs` stores append-only application events, optional user FK (`SET NULL` on user deletion), action/entity/description, request metadata, and creation time. Indexes support created-time, user/time, and action/time queries. The application API exposes read-only audit access. `AppSettings` stores non-secret key/value settings with a unique key and timestamps; secrets must remain in environment configuration.

The migration was reviewed for destructive operations and applied to the existing `finora_dev` database without dropping data. Migration history contains `20261123175541_InitialIdentityAndAudit`. Accounting workflow tables are introduced by Phase 2 (below).

# Phase 2 schema (migrations `20261123211329_CompanyAccountingFoundation`, `20261123212321_AddAccountingIntegrityConstraints`)

Phase 2 adds three tables with UUID primary keys and UTC `TIMESTAMPTZ` lifecycle columns, applied additively with no destructive operations.

`Companies` stores the single-company profile (identity, address, contact, `CurrencyCode` default `IDR`, `TimeZone` default `Asia/Jakarta`, `FiscalYearStartMonth` default 1). `CK_Companies_Singleton` fixes `Id` to `00000000-0000-0000-0000-000000000001`; `CK_Companies_CurrencyCode` enforces uppercase three-letter codes; `CK_Companies_FiscalYearStartMonth` enforces 1–12.

`Accounts` stores the chart of accounts: unique `AccountCode`, five `AccountType` values with matching `NormalBalance` (Debit/Credit), optional self-referencing `ParentAccountId` with `ON DELETE RESTRICT`, header/detail, system-account and active flags, and display order. Checks enforce type/balance ranges (`CK_Accounts_AccountType`, `CK_Accounts_NormalBalance`), normal balance matching per type (`CK_Accounts_NormalBalanceMatchesType`), and no self-parenting (`CK_Accounts_NotOwnParent`). Indexes cover code uniqueness, type/active/order listing, and parent lookups.

`FiscalPeriods` stores Annual and Monthly periods with date range, `Status` (Open/Closed), `IsCurrent`, and optional `ParentPeriodId` with `ON DELETE RESTRICT` (monthly periods reference their annual parent; annual periods have none). Checks enforce date order (`CK_FiscalPeriods_DateRange`), type/status ranges (`CK_FiscalPeriods_Type`, `CK_FiscalPeriods_Status`), annual-has-no-parent and monthly-has-parent (`CK_FiscalPeriods_AnnualParent`), and current-is-monthly (`CK_FiscalPeriods_CurrentIsMonthly`). A partial unique index (`IX_FiscalPeriods_IsCurrent` WHERE `IsCurrent = TRUE`) guarantees a single current period at the database level; unique name and per-parent date-range indexes prevent duplicate and overlapping operational periods.

Migration history in `finora_dev` after Phase 2: `20261123175541_InitialIdentityAndAudit`, `20261123211329_CompanyAccountingFoundation`, `20261123212321_AddAccountingIntegrityConstraints`. Phase 1 data was preserved (3 roles, 0 users, 0 audit records) and the new tables were verified empty.

# Phase 3 schema (migration `20261125075912_AddGeneralJournal`)

Phase 3 adds three journal tables with UUID primary keys, UTC `TIMESTAMPTZ` lifecycle columns, and `NUMERIC(20,2)` money columns (no floating point), applied additively with no destructive operations and no changes to Phase 1/2 tables.

`JournalEntries` stores one journal document: unique `JournalNumber` (`JV-{year}-{000001}`), `JournalDate`, `Description` (max 500), optional `ReferenceNumber`, `Status` (0 Draft / 1 Posted / 2 Reversed), `TotalDebit`/`TotalCredit`, required `FiscalPeriodId`, audit actors (`CreatedBy`, `PostedBy`, `ReversedBy` → `AspNetUsers`, `SET NULL`), posting/reversal timestamps, and self-referencing `ReversalOfJournalId`. Checks: `CK_JournalEntries_Status` (0–2), `CK_JournalEntries_TotalsNonNegative`, `CK_JournalEntries_PostedBalanced` (every Posted row must have positive equal totals and a `PostedAt`), `CK_JournalEntries_ReversedMetadata` (Reversed requires `ReversedAt`). Indexes: unique `IX_JournalEntries_JournalNumber`, unique partial `IX_JournalEntries_ReversalOfJournalId` (`WHERE ReversalOfJournalId IS NOT NULL` — exactly one reversal per original), plus lookups on `JournalDate`, `Status`, `FiscalPeriodId`, and the three actors.

`JournalLines` stores the double-entry lines: `JournalEntryId` (FK cascade), `AccountId` (FK restrict), optional `Description`, `Debit`/`Credit`, and `LineNumber`. Checks: `CK_JournalLines_LineNumberPositive` (≥ 1), `CK_JournalLines_NonNegative`, and `CK_JournalLines_OneSide` (exactly one of debit or credit is positive per line). Unique `IX_JournalLines_JournalEntryId_LineNumber` keeps line numbers stable per journal; further indexes cover `JournalEntryId` and `AccountId`.

`JournalSequences` is the concurrency-safe per-year numbering counter: `Year` primary key, `LastNumber`, `UpdatedAt`, with `CK_JournalSequences_LastNumber` (`>= 0`). Allocation happens inside the creating transaction (`INSERT ... ON CONFLICT DO NOTHING` then `UPDATE ... LastNumber + 1`), so numbers are unique under concurrency; gaps are allowed.

Two database triggers enforce the lifecycle independently of application code (PL/pgSQL, `ERRCODE 23514`, Indonesian messages): `trg_journal_entries_protect` blocks physical `DELETE` of non-Draft journals, and `trg_journal_lines_protect` blocks `UPDATE`/`DELETE` of lines belonging to non-Draft journals. Draft deletion remains a physical delete and is allowed.

Migration history in `finora_dev` after Phase 3: `20261123175541_InitialIdentityAndAudit`, `20261123211329_CompanyAccountingFoundation`, `20261123212321_AddAccountingIntegrityConstraints`, `20261125075912_AddGeneralJournal`. Phase 1/2 data was preserved (3 roles, 0 users, 0 audit records), the new journal tables were verified empty, and insert statistics on all tables remained zero — the database was never reset, dropped, or modified beyond the additive migration. Full column-level detail lives in the migration file itself; workflow semantics are documented in `docs/general-journal.md`.

# Phase 4 schema — no migration

Phase 4 (General Ledger & Trial Balance) introduces **no migration, no tables, and no columns**. Reports are computed read-only at request time from the Phase 3 source of truth (`JournalEntries` + `JournalLines`):

- Inclusion filter: `JournalEntries.Status <> 0` (Draft excluded; Posted **and** Reversed originals included, together with their Posted reversal journals — both sides of a reversal are therefore present and net to zero for a full reversal).
- Aggregates are SQL-side (`SUM`/`GROUP BY`/`COUNT` with `JournalDate` range predicates and `AccountId` fan-out), never by loading all `JournalLines` into memory.
- Saldo is derived from `Debit`/`Credit` with `Accounts.NormalBalance` sign rules; no stored running balance exists anywhere, so GL and trial balance cannot drift apart.
- Report endpoints are GET-only under the `Authenticated` policy; they perform zero writes to any table (verified: `pg_stat_user_tables` counters unchanged after the full E2E run).

Because nothing is added to the schema, `finora_dev` remains at 4 migrations with all business tables empty and insert statistics at zero. Calculation conventions, worked examples, and the endpoint contract are documented in `docs/general-ledger-trial-balance.md`.

# Phase 5 schema (migration `20261129004725_AddFinancialNotes`)

Phase 5 adds exactly one migration, and it is strictly additive — no `DropTable`, no `DropColumn`, no reset, and no change to any Phase 1–4 table:

`FinancialNotes` stores the **narrative text only** of the Catatan atas Laporan Keuangan (CALK): UUID primary key `Id`, `Title` (`character varying(200)`, NOT NULL), `Content` (`character varying(4000)`, NOT NULL), nullable actor columns `CreatedBy`/`UpdatedBy` (UUID, soft references with no FK constraints declared), and `CreatedAt`/`UpdatedAt` (`timestamp with time zone`). Check constraints `CK_FinancialNotes_Title` (length 1–200) and `CK_FinancialNotes_Content` (length 1–4000) mirror the API validation at the database level. Index `IX_FinancialNotes_CreatedAt` supports list ordering. The table never stores a report number: every figure in the Laporan Posisi Keuangan, Laporan Laba Rugi, and CALK is computed at request time from Phase 3 journals, exactly like Phase 4.

The three statement reports themselves add **no tables and no columns**. They reuse the Phase 3 source of truth (`JournalEntries.Status <> 0` — Draft excluded, Posted and Reversed originals plus their Posted reversals included) with SQL-side aggregates, the same inclusion filter and sign convention as the Phase 4 general ledger and trial balance.

Migration history in `finora_dev` after Phase 5: `20261123175541_InitialIdentityAndAudit`, `20261123211329_CompanyAccountingFoundation`, `20261123212321_AddAccountingIntegrityConstraints`, `20261125075912_AddGeneralJournal`, `20261129004725_AddFinancialNotes` (5 rows). The Phase 5 migration was applied through the application's startup migration path (`Database:ApplyMigrationsOnStartup`); verified after: `FinancialNotes` present with 0 rows, Phase 1–4 data untouched, and `pg_stat_user_tables` insert/update/delete counters at zero for every business table — `finora_dev` was never written to or reset. Calculation conventions, the equation, the Cash Flow scope decision, and worked examples are documented in `docs/financial-statements.md`.

# Phase 6 schema (migration `20261201015734_AddCashBankManagement`)

Phase 6 adds one strictly additive migration with seven tables — no `DropTable`, no `DropColumn`, no reset, and no change to any Phase 1–5 table:

- `CashAccounts` — the cash registry: UUID `Id`, unique FK `AccountId` → `Accounts` (a COA leaf; a COA may register in at most one of the two registries, checked on create), `Description`, `IsActive`, timestamps. No balance column exists anywhere: saldo is computed from Posted journals exactly like Phase 4.
- `BankAccounts` — the bank registry with the same unique 1:1 COA mapping plus `BankName` (≤100), `AccountName` (≤200), `BranchName`, `Description`, `IsActive`, and `AccountNumber character varying(34)`. The raw number is stored server-side only; every API response, audit description, and screen renders `CashBankRules.MaskAccountNumber` (last four digits, `****1234`) and the full number never leaves the server.
- `CashTransactions` / `BankTransactions` — module transactions: unique `TransactionNumber character varying(32)` in the `CR|CP|BR|BP|TR-{yyyy}-{6digit}` shape, `Type`/`TransferType` integers, account links (`CashAccountId`/`BankAccountId`, `CounterpartAccountId`, and for transfers `TransferSourceAccountId` + `TransferDestinationAccountId`), `TransactionDate`, `Description` (≤500), `ReferenceNumber` (≤100), `Amount numeric(20,2)`, `Status` (Draft/Posted/Reversed), the `JournalEntryId` FK back to the Phase 3 source of truth, and actor/timestamp columns (`CreatedBy`, `PostedBy`/`PostedAt`, `ReversedBy`/`ReversedAt`).
- `BankReconciliations` — one reconciliation per bank account and period: `PeriodStart`/`PeriodEnd`, the statement's `OpeningBalance`/`ClosingBalance numeric(20,2)`, `Status` (Draft → InProgress → Completed), `CreatedBy`, and `CompletedBy`/`CompletedAt` set only by a successful completion.
- `StatementLines` — manual statement entries under a reconciliation (`ReconciliationId` FK): `TransactionDate`, `Description`, `ReferenceNumber`, `Debit` and `Credit numeric(20,2)` (exactly one side non-zero — deposit = Credit, withdrawal = Debit), `ExternalReference`, `MatchStatus`, and the match record `MatchedTransactionId` → `BankTransactions` with `MatchedBy`/`MatchedAt`.
- `TransactionSequences` — the number allocator: composite key (`Year`, `Prefix` → `LastNumber`), incremented inside the same database transaction as the row insert, so numbers are race-safe and a conflict surfaces as HTTP 409 instead of a duplicate.

Migration history in `finora_dev` after Phase 6: the five Phase 1–5 ids plus `20261201015734_AddCashBankManagement` (6 rows). The Phase 6 migration was applied through the application's startup migration path (`Database:ApplyMigrationsOnStartup`); verified after: all seven Phase 6 tables present with 0 rows, zero `DROP`/`TRUNCATE`/`DELETE`/`UPDATE` statements in the applied migration, and every Phase 1–5 table untouched — `finora_dev` was never written to or reset. Reconciliation semantics, the statement sign convention, and the transaction lifecycle are documented in `docs/cash-bank-management.md`.

# Phase 7 schema (migration `20261203031711_AddAccountsReceivablePayable`)

Phase 7 adds one strictly additive migration with five tables — no `DropTable`, no `DropColumn`, no reset, and no change to any Phase 1–6 table. The subledger stores its own `OutstandingAmount`, but that number is derived from the original amount minus payment allocations and is reconciled against the Phase 3 journals; General Journal remains the accounting source of truth.

- `Customers` — the customer master: UUID `Id`, unique `CustomerCode` (`varchar(32)`), `Name` (`varchar(200)`), optional contact/email/phone/address/NPWP fields, optional `ReceivableAccountId` → `Accounts` (`RESTRICT`, default AR mapping), `PaymentTermsDays` (check 0–3650), `IsActive`, and UTC timestamps. Unique code index plus a name index.
- `Suppliers` — the supplier master with the same shape and constraints, using unique `SupplierCode` and optional `PayableAccountId` → `Accounts` (`RESTRICT`).
- `Receivables` — one AR document: unique `ReceivableNumber` (`AR-{yyyy}-{6digit}`), `CustomerId` → `Customers` (`RESTRICT`), `TransactionDate`/`DueDate` (`date`), `Description` (`varchar(500)`), optional `ReferenceNumber`, `OriginalAmount`/`OutstandingAmount` (`numeric(20,2)`), `Status` (0 Draft / 1 Open / 2 PartiallyPaid / 3 Paid / 4 Reversed), `ReceivableAccountId` + `CounterpartAccountId` → `Accounts` (`RESTRICT`), optional unique `JournalEntryId` → `JournalEntries` (`RESTRICT`), and actor/timestamp columns. Checks enforce positive original amount, non-negative outstanding, due date ≥ transaction date, and consistent status/outstanding/journal metadata combinations: `CK_Receivable_Draft`, `CK_Receivable_Open`, `CK_Receivable_Partial`, `CK_Receivable_Paid`, `CK_Receivable_Posted`, `CK_Receivable_Reversed` (Reversed requires journal, posting stamp, reversal stamp, and zero outstanding). Indexes cover unique number, unique non-null journal, status, due date, account links, customer + transaction date, and actors.
- `Payables` — the AP mirror of `Receivables` with unique `PayableNumber` (`AP-{yyyy}-{6digit}`), `SupplierId`, and the same checks/indexes (`CK_Payable_*`, unique non-null journal, supplier + transaction date).
- `PaymentAllocations` — the link between a Posted cash/bank payment and one AR/AP subject: `PaymentKind` (0 Cash / 1 Bank), exactly one of `CashTransactionId`/`BankTransactionId`, exactly one of `ReceivableId`/`PayableId` with the matching `CustomerId`/`SupplierId`, `Amount` (`numeric(20,2)`, check > 0), `AllocationDate`, `CreatedBy`, `CreatedAt`. Checks `CK_PaymentAllocation_Payment` and `CK_PaymentAllocation_Subject` enforce the XOR shapes; four unique composite indexes prevent duplicate (payment, subject) rows for each payment kind; further indexes cover every party/subject FK. No journal column exists here — allocation never creates a journal.

Migration history in `finora_dev` after Phase 7: the six Phase 1–6 ids plus `20261203031711_AddAccountsReceivablePayable` (7 rows). The Phase 7 migration was applied through the application's startup migration path (`Database:ApplyMigrationsOnStartup`); verified after: all five Phase 7 tables present with 0 rows, migration history at 7, Phase 1 data intact (3 roles, 0 users, 0 audit records), and no reset/drop/destructive operation — `finora_dev` was never written to beyond the additive migration. Subledger lifecycle, allocation invariants, aging buckets, and reconciliation semantics are documented in `docs/accounts-receivable-payable.md`.

# Phase 8 schema (migration `20261205005732_AddSalesPurchaseInvoices`)

Phase 8 adds one strictly additive migration with four tables — no `DropTable`, no `DropColumn`, no reset, and no change to any Phase 1–7 table. Money columns use `numeric(20,2)`; quantities use `numeric(18,4)`; every document line references a usable COA leaf by `RESTRICT`. The invoice is the commercial document, while the Phase 3 journal and the Phase 7 AR/AP subledger remain the accounting source of truth.

- `SalesInvoices` — one sales document: UUID `Id`, unique `InvoiceNumber` (`varchar(32)`, `SI-{yyyy}-{6digit}`), `CustomerId` → `Customers` (`RESTRICT`), `InvoiceDate`/`DueDate` (`date`), `Description` (`varchar(500)`), optional `ReferenceNumber` (`varchar(100)`), `Subtotal`/`DiscountAmount`/`TotalAmount` (`numeric(20,2)`), `Status` (0 Draft / 1 Posted / 2 Reversed), `ReceivableAccountId` → `Accounts` (`RESTRICT`, chosen from the customer default or a valid AR override), optional unique `ReceivableId` → `Receivables` (`RESTRICT`), optional unique `JournalEntryId` and `ReversalJournalId` → `JournalEntries` (`RESTRICT`), actor/timestamp columns (`CreatedBy`, `PostedBy`/`PostedAt`, `ReversedBy`/`ReversedAt`), and UTC `CreatedAt`/`UpdatedAt`. Checks: `CK_SalesInvoices_Status` (0–2), `CK_SalesInvoices_Money` (`Subtotal > 0`, `0 ≤ Discount ≤ Subtotal`, `TotalAmount = Subtotal − Discount`, `Total > 0`), `CK_SalesInvoices_DueDate` (`DueDate ≥ InvoiceDate`), and the lifecycle checks `CK_SalesInvoices_Draft` (Draft has no AR/journal/reversal/posting stamps), `CK_SalesInvoices_Posted` (Posted has AR + journal, no reversal, posting stamp, no reversal stamp), `CK_SalesInvoices_Reversed` (Reversed has AR + original journal + reversal journal + posting and reversal stamps). Indexes cover unique invoice number, unique non-null AR/journal/reversal links, `(CustomerId, InvoiceDate)`, status, invoice date, and `ReceivableAccountId`.
- `SalesInvoiceLines` — ordered lines under `SalesInvoices` (`CASCADE`): `LineNumber`, `Description` (`varchar(300)`), optional `Unit` (`varchar(20)`), `Quantity numeric(18,4)`, `UnitPrice`/`DiscountAmount`/`LineTotal` (`numeric(20,2)`), and `RevenueAccountId` → `Accounts` (`RESTRICT`, must be active non-header Revenue). Checks: line number ≥ 1, quantity > 0, unit price ≥ 0, `0 ≤ Discount ≤ Quantity × UnitPrice`, line total > 0. Unique `(SalesInvoiceId, LineNumber)` plus an account index.
- `PurchaseInvoices` — the purchase mirror: unique `InvoiceNumber` (`PI-{yyyy}-{6digit}`), `SupplierId`, optional `SupplierInvoiceReference` (`varchar(100)`), `PayableAccountId` → `Accounts` (`RESTRICT`, Liability), optional unique `PayableId` → `Payables`, optional unique `JournalEntryId`/`ReversalJournalId`, and the same lifecycle/money/date checks (`CK_PurchaseInvoices_*`). Indexes include unique invoice number, unique non-null payable/journal/reversal links, `(SupplierId, InvoiceDate)`, a plain `SupplierInvoiceReference` index, and a unique filtered `(SupplierId, SupplierInvoiceReference)` index `WHERE SupplierInvoiceReference IS NOT NULL` to prevent the same supplier document being recorded twice.
- `PurchaseInvoiceLines` — ordered lines under `PurchaseInvoices` (`CASCADE`): the same quantity/price/discount/line-total shape and checks, with `AccountId` → `Accounts` (`RESTRICT`, must be active non-header Expense or Asset). Unique `(PurchaseInvoiceId, LineNumber)` plus an account index.

Migration history in `finora_dev` after Phase 8: the seven Phase 1–7 ids plus `20261205005732_AddSalesPurchaseInvoices` (8 rows). The migration was applied with `dotnet ef database update` using an explicit connection string, after verifying it on isolated `finora_phase1_test`. Post-migration inspection: all four Phase 8 tables (`SalesInvoices`, `SalesInvoiceLines`, `PurchaseInvoices`, `PurchaseInvoiceLines`) exist; checked counts were `Companies=0`, `Accounts=0`, `JournalEntries=0`, `Receivables=0`, `Payables=0`, `SalesInvoices=0`, `PurchaseInvoices=0`; the migration contains only `CreateTable`/`CreateIndex` operations and no `DROP`, `TRUNCATE`, `DELETE`, or `UPDATE`, so no existing row was changed. Numbering, totals, posting/reversal, payment-status derivation, summaries, and frontend behavior are documented in `docs/sales-purchase-management.md`.

# Phase 9 schema (migration `20261206041324_AddFixedAssetManagement`)

Phase 9 adds one strictly additive migration with four tables — no `DropTable`, no `DropColumn`, no reset, and no change to any Phase 1–8 table. Money uses `numeric(20,2)`; all calculated book values are kept in the asset/schedule rows only for historical reporting, while the general journal remains the accounting source of truth.

- `FixedAssetCategories` — category defaults: UUID `Id`, unique `CategoryCode varchar(32)`, `CategoryName varchar(150)`, optional `Description varchar(500)`, five account FKs (`AssetAccountId`, `AccumulatedDepreciationAccountId`, `DepreciationExpenseAccountId`, optional gain/loss accounts; all `RESTRICT`), `DefaultUsefulLifeMonths`, `DefaultDepreciationMethod` (straight-line only), `IsActive`, and UTC timestamps. Checks: positive useful life and method `IN (0)`. Indexes: unique category code and `(IsActive, CategoryName)`.
- `FixedAssets` — asset register: UUID `Id`, unique `AssetCode varchar(32)` (`FA-{yyyy}-{6digit}`), `AssetName varchar(200)`, optional description/location/serial/supplier reference, `CategoryId`, `AcquisitionDate`, nullable `CapitalizationDate`, cost/residual `numeric(20,2)`, useful life 1–1200, lifecycle status 0–4, source type 0–1, purchase invoice/line links, account snapshot FKs, manual capitalization counterpart FK, capitalization/reversal journal FKs, optional reversal journal, actor/timestamp columns. Checks: `CK_FixedAssets_Status`, `CK_FixedAssets_Money` (`cost > 0`, `0 ≤ residual ≤ cost`), `CK_FixedAssets_UsefulLife`, `CK_FixedAssets_Method` (`IN (0)`), `CK_FixedAssets_Source` (Manual has no purchase links; PurchaseInvoice has both), `CK_FixedAssets_Date` (capitalization ≥ acquisition), and lifecycle metadata checks for Draft, Capitalized, and Reversed states. Indexes: unique asset code, unique filtered reversal journal, `(CategoryId, Status)`, `(Status, AcquisitionDate)`, capitalization date, purchase links, and account/actor lookups.
- `DepreciationSchedules` — deterministic schedule rows: UUID `Id`, `AssetId` FK `RESTRICT`, year/month/period-end date, opening/depreciation/accumulated/closing `numeric(20,2)`, status 0 Unposted / 1 Posted, optional unique `JournalEntryId`, `PostedBy`/`PostedAt`, timestamps. Checks: period 1900–9998 / month 1–12, status 0–1, non-negative values, `opening = closing + depreciation`, unposted metadata empty, posted metadata present. Unique `(AssetId, PeriodYear, PeriodMonth)` prevents duplicate schedules; unique filtered `JournalEntryId` prevents one journal from serving two rows; indexes cover status/period and period date.
- `FixedAssetDisposals` — one disposal per asset: UUID `Id`, unique `AssetId` FK `RESTRICT`, `DisposalDate`, disposal type 0–2, proceeds/accumulated/net book value/gain-loss `numeric(20,2)`, optional proceeds/gain/loss account FKs, unique `JournalEntryId` FK `RESTRICT`, `Reason varchar(500)`, `DisposedBy`/`DisposedAt`, `CreatedAt`. Checks: type range, non-negative proceeds/accumulated/book value, and `GainLoss = Proceeds - NetBookValue`. Indexes cover unique asset, unique journal, disposal date/type, accounts, and actor.

Migration history in `finora_dev` after Phase 9: the eight Phase 1–8 ids plus `20261206041324_AddFixedAssetManagement` (9 rows). The migration was first applied to isolated `finora_phase1_test`, then applied to `finora_dev` with `dotnet ef database update` using an explicit connection string. Post-migration inspection: all four Phase 9 tables exist; checked counts were `Accounts=0`, `JournalEntries=0`, `SalesInvoices=0`, `PurchaseInvoices=0`, `FixedAssets=0`, `FixedAssetCategories=0`. The migration's applied `Up` path contains only `CreateTable`/`CreateIndex` operations and no `DROP`, `TRUNCATE`, `DELETE`, or `UPDATE`; no existing row was changed. Its standard `Down` method contains reverse `DropTable` statements for only the four new Phase 9 tables and was **not** executed (no rollback). Capitalization/depreciation/disposal journal semantics, report derivations, and limitations are documented in `docs/fixed-asset-management.md`.

# Phase 10 schema (migration `20261208003342_Phase10PeriodEnd`)

Phase 10 adds one strictly additive migration with six tables, their indexes/check constraints, and
one trigger/function — no `DropTable`, no `DropColumn`, no reset, and no change to any Phase 1–9
table or historical journal. The Fiscal Period remains the source of truth; the new tables store
workflow state, immutable validation snapshots, checkpoint results, adjustment links, closing
history, and year-end configuration.

- `PeriodEndWorkflows` — one row per Fiscal Period (`FiscalPeriodId` unique, `RESTRICT`): UUID `Id`,
  `Status` 0–5 (`NotStarted`, `InProgress`, `ReadyForReview`, `ReadyToClose`, `Closed`, `Reopened`),
  actor/timestamp pairs for start/submit/approve/close, `LastValidationId`, `LastValidationHash`
  (`varchar(64)`), `LastValidatedAt`, and UTC `CreatedAt`/`UpdatedAt`. Check
  `CK_PeriodEndWorkflows_Status`; actor FKs `SetNull`; indexes on `FiscalPeriodId` (unique),
  `Status`, and each actor.
- `PeriodEndValidations` — immutable snapshot header: UUID `Id`, `FiscalPeriodId` (`RESTRICT`),
  `IsYearEnd`, `IsFinal`, `OverallStatus` 0–2, `PassedCount`/`WarningCount`/`FailedCount`,
  `DataHash varchar(64)`, `RunBy` (`SetNull`), `RunAt`, `CreatedAt`. Checks
  `CK_PeriodEndValidations_Overall` and `CK_PeriodEndValidations_Counts`; indexes on
  `(FiscalPeriodId, RunAt)`, `DataHash`, and `RunBy`.
- `PeriodEndChecklistResults` — one row per area per validation (`ValidationId` `CASCADE`):
  `AreaCode varchar(8)`, `AreaName varchar(160)`, `Status` 0–3, `IsBlocker`, `ActualValue`/
  `ExpectedValue` (`varchar(500)`), `Difference numeric(20,2)`, `Message varchar(1000)`,
  `Reference varchar(500)`, `SortOrder`, `EvaluatedAt`, `CreatedAt`. Check
  `CK_PeriodEndChecklistResults_Status`; unique `(ValidationId, AreaCode)` and non-unique
  `(ValidationId, SortOrder)`.
- `PeriodEndAdjustments` — link from a period to an adjustment journal: UUID `Id`,
  `FiscalPeriodId` (`RESTRICT`), unique `JournalEntryId` (`RESTRICT`), optional `Notes
  varchar(500)`, `CreatedBy` (`SetNull`), `CreatedAt`. The journal itself remains a normal Phase 3
  journal with the ordinary Draft → Posted → Reversed lifecycle.
- `PeriodEndClosings` — closing history for monthly and year-end closes: UUID `Id`,
  `FiscalPeriodId` (`RESTRICT`), `ClosingType` 0–1 (PeriodEnd/YearEnd), `Status` 0–1
  (Closed/Reopened), `IsActive`, `FinalValidationId`, closing/reversal journal FKs
  (`RESTRICT`), `ClosedBy`/`ClosedAt`, `ReopenedBy`/`ReopenedAt`, `ReopenReason varchar(500)`,
  `Notes varchar(1000)`, `CreatedAt`. Checks enforce status/type ranges, active-versus-reopened
  consistency, required close timestamp, required reopen reason when reopened, and non-null
  `ClosedAt`; filtered unique indexes enforce one active closing per `(FiscalPeriodId,
  ClosingType)` and one closing/reversal journal link per row.
- `YearEndClosingSettings` — singleton retained-earnings configuration: UUID `Id`,
  `RetainedEarningsAccountId` (`RESTRICT`), `CreatedBy`/`UpdatedBy` (`SetNull`), and UTC timestamps.
  The account is always validated as an active, non-header Equity account; no account id or name is
  hardcoded.

The migration also installs `finora_guard_posted_journal_period()` and
`TR_JournalEntries_GuardPostedPeriod` on `JournalEntries`. For any non-Draft insert or update of
`Status`/`FiscalPeriodId`, the trigger locks the target `FiscalPeriods` row `FOR UPDATE` and raises
an exception unless its status is Open. This serializes posting against closing and is the
database-level backstop for the posting-vs-close race.

Migration history in `finora_dev` after Phase 10: the nine Phase 1–9 ids plus
`20261208003342_Phase10PeriodEnd` (10 rows). The migration was first applied to isolated
`finora_phase1_test`, then applied to `finora_dev` with `dotnet ef database update` using an
explicit connection string. Post-migration inspection: all six Phase 10 tables exist; checked
business counts were unchanged and all Phase 10 tables were at 0 rows; the guard trigger was
present. The applied `Up` path contains only `CreateTable`/`CreateIndex` and the trigger SQL, with
no `DROP`, `TRUNCATE`, `DELETE`, or `UPDATE` of existing rows. The standard `Down` only drops the six
new tables and the trigger/function and was **not** executed. All integration fixtures include the
six Phase 10 tables in their `TRUNCATE` cleanup list.

Phase 10 integration coverage (`Phase10PeriodEndTests`):

- Monthly workflow start/validate/submit/approve/close/reopen/reclose with preserved history,
  duplicate-close rejection, and stage-order/role/CSRF enforcement.
- Backend checklist A–H with blockers versus warnings, including bank reconciliation, AR/AP
  subledger differences, draft invoices, fixed-asset register-vs-GL reconciliation, and stale-hash
  detection.
- Atomic rollback when final validation fails; failed close leaves the period and workflow
  unchanged.
- Concurrent close, concurrent validation, concurrent year-end close, and reopen-vs-new-transaction
  races; exactly one active closing/journal and consistent period state.
- Closed-period rejection for journals, cash/bank, AR/AP, sales/purchase, and fixed-asset
  capitalization, plus service guards and the trigger for depreciation/disposal paths.
- Adjustment journal uses the existing General Journal Draft → Posted lifecycle and rejects missing
  reference, fewer than two lines, and unbalanced totals.
- Year-end profit and loss closing into the configured Equity account, closing-journal reversal on
  reopen, negative profit without absolute-value masking, and year-end history.
- Audit actions for start/validate/submit/approve/close/adjustment/year-end/reopen/closing journal,
  staged atomically with data.
