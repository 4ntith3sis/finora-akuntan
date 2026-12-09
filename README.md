# Finora

Phases 1–10 have passed their documented quality gates: foundation, company/accounting setup, general journal, general ledger & trial balance, financial statements, cash & bank management, accounts receivable & accounts payable, sales & purchase management, fixed asset management, and period-end/year-end closing. Phase 11 (QA & deployment) requires explicit approval.

Web-Based Accounting & Financial Management System. Phases 1–10 are complete; QA hardening and deployment are not implemented.

## Stack
- ASP.NET Core Web API / .NET 10, EF Core, Npgsql
- Next.js App Router, React, TypeScript, Tailwind CSS
- PostgreSQL via Docker Compose; xUnit

## Prerequisites
.NET 10 SDK, Node.js 24 LTS/npm, Docker Desktop with Compose, and Git.

## Setup
```sh
cp .env.example .env
# Change POSTGRES_PASSWORD and matching ConnectionStrings__Finora password locally.
docker compose up -d
```
API (from repository root):
```sh
export DOTNET_ROOT="/opt/homebrew/opt/dotnet@10/libexec"
export PATH="/opt/homebrew/opt/dotnet@10/bin:$PATH"
dotnet run --project apps/api/Finora.API --urls http://localhost:5100
```
Web app (in another terminal):
```sh
cd apps/web
cp .env.example .env.local
npm ci
npm run dev
```
Open http://localhost:3000. Swagger/OpenAPI document is at `/openapi/v1.json` in Development. API uses port 5100 because macOS may reserve 5000 for system services.

## Tests
```sh
dotnet test Finora.sln
cd apps/web && npm run lint && npx tsc --noEmit && npm run build
```
Integration tests use ASP.NET Core TestServer; PostgreSQL connectivity verification requires Compose running.

## Phase 1 authentication (PASS)

Review the migration before applying it. Run migrations with `ConnectionStrings__Finora` explicitly set to the intended database, for example `dotnet ef database update --project apps/api/Finora.Infrastructure --startup-project apps/api/Finora.API`. This repository's design-time factory intentionally refuses an implicit database target. Do not reset or drop the development database. Configure the API's connection string (for local runs, use the ignored development settings or environment variables), then enable server-side bootstrap with `Bootstrap__Enabled=true`, `Bootstrap__Email`, `Bootstrap__FullName`, and `Bootstrap__Password`; the bootstrap password must be supplied through a local secret/environment and never committed. Roles are Administrator, Accountant, and Viewer. The bootstrap is idempotent and will not overwrite an existing account. Sign in at `/login`. Authentication uses secure HTTP-only cookies and CSRF request tokens. Integration/security verification passed; Phase 1 is PASS.

## Phase 2 company & accounting foundation (PASS)

Adds the singleton company profile (`/settings/company`), chart of accounts with an idempotent 28-account template (`/accounting/chart-of-accounts`), and fiscal periods with idempotent annual-plus-monthly generation (`/accounting/fiscal-periods`). Mutations are Administrator-only on the backend with CSRF; reads are available to all three roles. Two additive migrations (`20261123211329_CompanyAccountingFoundation`, `20261123212321_AddAccountingIntegrityConstraints`) enforce integrity constraints at the database level. Verification: 12 unit + 29 integration tests (0 failed, 0 skipped), clean NuGet and npm vulnerability audits, frontend lint/tsc/build pass, headless Chrome end-to-end 20/20, and additive migration of `finora_dev` with Phase 1 data intact. See [docs](docs/TESTING.md) for the full evidence.

## Phase 3 general journal (PASS)

Adds the general journal module at `/accounting/general-journal` (list with search/date/period/account/status/creator filters, sort, pagination, Rupiah formatting), plus create, detail, and edit routes. Journal numbers `JV-{year}-{000001}` are allocated backend-only from a concurrency-safe per-year sequence and kept across draft edits. The Draft → Posted → Reversed lifecycle enforces full posting validation (two or more lines, equal positive totals, active non-header accounts, Open period, date within period) with optimistic concurrency, reversal that creates a single opposite-value Posted journal while keeping the original, permanent Draft-only deletion protected by database triggers, five audit actions, and authorization: reads for all roles, mutations for Administrator/Accountant, audit history for Administrator. One additive migration (`20261125075912_AddGeneralJournal`) adds `JournalEntries`, `JournalLines`, and `JournalSequences` with integrity constraints. Verification: 21 unit + 59 integration tests (0 failed, 0 skipped, green twice), clean NuGet and npm vulnerability audits, frontend lint/tsc/build pass, headless Chrome end-to-end 64/64, and additive migration of `finora_dev` with Phase 1/2 data intact. See [general-journal.md](docs/general-journal.md) and [TESTING.md](docs/TESTING.md) for full details.

## Phase 4 general ledger & trial balance (PASS)

Adds read-only `/accounting/general-ledger` and `/accounting/trial-balance` reports computed at request time from Posted journals — no new migration and no stored balances. The ledger has an accounts view (opening/mutations/closing with a global debit/credit integrity check) and a single-account transactions view with running balance; the trial balance reports totals, difference, and a balance banner that never hides an imbalance. CSV exports use UTF-8 BOM and authoritative filenames. Verification: 30 unit + 83 integration tests, frontend lint/tsc/build, and headless Chrome 96/96 against the isolated test database; `finora_dev` remained at 4 migrations and was never written to. See [general-ledger-trial-balance.md](docs/general-ledger-trial-balance.md).

## Phase 5 financial statements (PASS)

Adds `/reports/financial-statements` with Laporan Posisi Keuangan, Laporan Laba Rugi, and CALK over the same Posted-journal source of truth. One additive migration (`20261129004725_AddFinancialNotes`) stores narrative note text only; every report figure is computed per request, with no auto-balance. Laporan Arus Kas is deliberately absent because cash-flow classification needs the cash/bank ledger. Verification: 35 unit + 105 integration tests, frontend gates, and headless Chrome 82/82. See [financial-statements.md](docs/financial-statements.md).

## Phase 6 cash & bank management (PASS)

Adds `/cash`, `/bank/accounts`, `/bank/transactions`, and `/bank/reconciliation`: thin cash/bank registries mapped 1:1 to COA leaves, Draft → Posted → Reversed transactions, three transfer kinds, and manual bank reconciliation with exact amount/direction matching and six completion blockers. Balances are always derived from Posted journals (no stored balance column); bank numbers are masked and never leave the server. One additive migration adds seven tables. Verification: 64 unit + 128 integration tests, frontend gates, and headless Chrome 137/137. See [cash-bank-management.md](docs/cash-bank-management.md).

## Phase 7 accounts receivable & accounts payable (PASS)

Adds `/customers`, `/suppliers`, `/receivables`, `/payables`, `/reports/ar-aging`, `/reports/ap-aging`, `/reports/ar-reconciliation`, and `/reports/ap-reconciliation`: customer/supplier masters, manual AR/AP with `AR|AP-{year}-{6digit}` numbering and atomic journal posting, payment allocation to Posted cash/bank payments without creating a second journal, partial/full settlement, five-bucket aging, and subledger-vs-GL reconciliation that reports differences as-is. Reversal is blocked while allocations exist, and allocations are serialized with advisory locks. One additive migration adds five tables (`Customers`, `Suppliers`, `Receivables`, `Payables`, `PaymentAllocations`). Verification: 127 unit + 192 integration tests (0 failed, 0 skipped), frontend lint/tsc/build with 30 routes, and `finora_dev` at 7 migrations with all Phase 7 tables empty and Phase 1 data intact. See [accounts-receivable-payable.md](docs/accounts-receivable-payable.md) and [TESTING.md](docs/TESTING.md) for details.

## Phase 8 sales & purchase management (PASS)

Adds `/sales/invoices`, `/sales/invoices/new`, `/sales/invoices/[id]`, `/purchases/invoices`, `/purchases/invoices/new`, `/purchases/invoices/[id]`, `/reports/sales-summary`, and `/reports/purchase-summary`. The backend owns numbering (`SI|PI-{year}-{6digit}`), line/header totals, Draft → Posted → Reversed transitions, one AR/AP plus one balanced multi-line journal per posting, proportional header-discount allocation with exact rounding, payment-status derivation from AR/AP, reversal guards while allocations exist, and summary aggregates over Posted invoices only. One additive migration (`20261205005732_AddSalesPurchaseInvoices`) adds four tables. Verification: 164 unit + 217 integration tests (0 failed, 0 skipped), frontend lint/tsc/build with 38 routes, and additive migration of `finora_dev` (8 migration-history rows; all four new tables present and empty; no reset/drop/delete executed). A reproducible browser E2E harness is not committed in this repository, so no browser E2E result is claimed for Phase 8. See [sales-purchase-management.md](docs/sales-purchase-management.md) and [TESTING.md](docs/TESTING.md) for details.

## Phase 9 fixed asset management (PASS)

Adds `/fixed-assets`, `/fixed-assets/new`, `/fixed-assets/[id]`, `/fixed-assets/categories`, `/fixed-assets/depreciation`, `/fixed-assets/disposals`, and four report routes (`register`, `depreciation`, `movements`, `disposals`). Asset numbers are backend-allocated as `FA-{year}-{6digit}`; Draft → Active/FullyDepreciated → Disposed uses status+timestamp claims, and manual capitalization, depreciation posting, batch posting, and disposal each run in one database transaction with an Open fiscal period. Purchase-invoice-sourced assets reuse the existing posted invoice journal and create no second purchase journal; the invoice cannot be reversed while it has an active asset. Depreciation is straight-line, full-month, starting the month after capitalization, with half-away-from-zero monthly rounding and a final period that absorbs residue. The backend computes every book value, accumulated depreciation, gain/loss, schedule, and report total; no stored balance table exists. One additive migration (`20261206041324_AddFixedAssetManagement`) adds four tables (`FixedAssetCategories`, `FixedAssets`, `DepreciationSchedules`, `FixedAssetDisposals`). Verification: 178 unit + 227 integration tests (0 failed, 0 skipped), frontend lint/tsc/build with 48 generated pages including all ten Phase 9 routes, and additive migration of `finora_dev` (9 migration-history rows; all Phase 9 tables present and empty; no reset/drop/delete executed). No browser E2E harness is committed, so no browser E2E claim is made. See [fixed-asset-management.md](docs/fixed-asset-management.md) and [TESTING.md](docs/TESTING.md) for details.

## Phase 10 period-end & closing (PASS)

Adds `/period-end`, `/period-end/[periodId]`, `/period-end/[periodId]/checklist`, `/period-end/[periodId]/adjustments`, `/period-end/history`, `/period-end/history/[closingId]`, `/year-end`, and `/year-end/[fiscalYearId]`. Monthly and annual workflows use backend-validated transitions (`NotStarted → InProgress → ReadyForReview → ReadyToClose → Closed → Reopened`) with AccountingWriter review steps and Administrator approve/close/reopen. The backend owns the A–H monthly checklist plus Y/Z year-end checks, stores every validation snapshot with actual/expected/difference/reference, detects stale hashes, and always runs a fresh final validation inside the closing transaction. Closing is atomic, audited, serialized by row locks and a database trigger that rejects posted journals in Closed periods. Adjustments use the existing General Journal Draft → Posted lifecycle and require a reference, at least two lines, and balanced totals. Year-end closes revenue/expense into an Administrator-configured active non-header Equity retained-earnings account, supports profit and loss without absolute-value masking, and reopens by reversing the closing journal through existing reversal semantics. Reopening preserves closing history and requires a reason. One additive migration (`20261208003342_Phase10PeriodEnd`) adds six tables and the posted-journal period guard; no existing data is reset. Verification: **184 unit + 242 integration tests (0 failed, 0 skipped)**, frontend `npm run lint` (0 problems), `npx tsc --noEmit` (exit 0), and `npm run build` (**56 generated pages**, including all eight Phase 10 routes). No browser E2E harness is committed, so no browser E2E claim is made. See [period-end-closing.md](docs/period-end-closing.md) and [TESTING.md](docs/TESTING.md) for details.

See [docs](docs/ARCHITECTURE.md) for architecture, API, database, testing, and roadmap details. Do not run `docker compose down -v` in development.
