# Fixed Asset Management (Phase 9)

Phase 9 adds a fixed-asset register, capitalization, straight-line depreciation, disposal/retirement, and read-only fixed-asset reports on top of the Phase 3 journal source of truth and the Phase 8 purchase-invoice module. It does not introduce a second accounting ledger: every capitalization, depreciation, and disposal journal is a normal balanced `JournalEntries`/`JournalLines` transaction, and every reported book value is derived from the register plus posted depreciation schedules.

Phase 9 is **PASS** under the evidence recorded in this document and in `docs/TESTING.md`. The implementation is intentionally scoped to a single-company, IDR, accrual, double-entry system with a SAK EMKM-oriented chart of accounts. It does not claim certification, tax compliance, revaluation, impairment accounting, or full SAK compliance.

## Scope

Implemented:

- Asset categories with default asset, accumulated-depreciation, depreciation-expense, gain, and loss accounts.
- Asset register with a Draft lifecycle, immutable `FA-{yyyy}-{6digit}` number, acquisition data, residual value, useful life, source type, location/serial/supplier references, and account snapshots.
- Manual capitalization that creates one posted journal: debit the asset account, credit an explicitly selected counterpart account.
- Purchase-invoice capitalization that reuses the existing posted purchase-invoice journal. It never creates a second purchase journal.
- Straight-line depreciation schedules and month-by-month or batch posting.
- Sale, write-off, and retirement disposal with one disposal journal and explicit proceeds/gain/loss accounts.
- Reversal of manual capitalization through an opposite posted journal.
- Fixed-asset dashboard and four reports: register, depreciation, movements, and disposals.
- Role authorization, CSRF protection on every mutation, audit actions, and database constraints.
- Ten frontend routes, including inline disposal detail (there is no separate disposal-detail route).

Not implemented, deliberately:

- Multi-company accounting, multi-currency, and consolidated fixed assets.
- Inventory, stock valuation, or fixed assets held for sale.
- Revaluation, fair-value measurement, complex impairment, component accounting, or changes in useful life/estimate.
- Tax depreciation, deferred tax, fiscal reconciliation, and tax reporting.
- Maintenance scheduling, insurance, barcode/QR scanning, and external ERP integration.
- Automatic cash/bank transactions for disposal proceeds. The proceeds account is posted directly in the disposal journal to avoid double accounting with Phase 6.
- Browser E2E automation. No Playwright/Puppeteer/Chrome harness is committed, so Phase 9 makes no browser E2E claim.

## Data model

The Phase 9 migration is additive: `20261206041324_AddFixedAssetManagement`. It creates four tables and does not alter, drop, reset, or delete Phase 0–8 data.

### `FixedAssetCategories`

Stores the category code/name/description, default useful life, default method, active flag, and default account mappings:

- `AssetAccountId` must be an active non-header Asset account.
- `AccumulatedDepreciationAccountId` must be an active non-header Asset account and must differ from the asset account.
- `DepreciationExpenseAccountId` must be an active non-header Expense account.
- `GainOnDisposalAccountId`, when present, must be an active Revenue account.
- `LossOnDisposalAccountId`, when present, must be an active Expense account.

The category is a default template, not a dynamic reference for historical assets. Asset creation/update copies the selected accounts onto the asset row, so changing a category later cannot silently rewrite an existing asset's accounting history. Account validation uses `AccountType`, not Indonesian account names, because the chart of accounts is configurable.

### `FixedAssets`

Stores the register. Money columns are `numeric(20,2)`; no floating point is used. The asset number is unique and immutable after creation. Important fields include:

- `CategoryId`, `AcquisitionDate`, `CapitalizationDate`, `AcquisitionCost`, `ResidualValue`, `UsefulLifeMonths`, `DepreciationMethod`.
- The five account snapshots: asset, accumulated depreciation, depreciation expense, gain on disposal, loss on disposal.
- `SourceType`: `Manual` or `PurchaseInvoice`, with the corresponding purchase-invoice and purchase-line links.
- `CapitalizationCounterpartAccountId` for manual capitalization.
- `CapitalizationJournalId`, `ReversalJournalId`, capitalization/reversal actors and timestamps.
- Lifecycle status: `Draft` (0), `Active` (1), `FullyDepreciated` (2), `Disposed` (3), `Reversed` (4).

Database checks enforce positive cost, residual within `[0, cost]`, positive useful life, straight-line-only method, source/link consistency, capitalization date not before acquisition, and lifecycle metadata shapes. A partial unique index prevents two reversals for the same asset; a unique asset-code index prevents duplicate numbers. Accounts, purchase invoices, purchase lines, journals, and users use restricted or `SET NULL` relationships as appropriate.

### `DepreciationSchedules`

One row per asset/month. Rows carry `PeriodYear`, `PeriodMonth`, `PeriodDate` (month end), opening book value, depreciation amount, accumulated depreciation, closing book value, posting status, journal link, posting actor, and timestamps.

- Unique `(AssetId, PeriodYear, PeriodMonth)` prevents duplicate schedules.
- Unique non-null `JournalEntryId` prevents one journal from being attached to more than one schedule.
- Check constraints require non-negative amounts, book-value continuity (`opening = closing + depreciation`), posted metadata, and unposted metadata.
- `AccumulatedDepreciation` is the scheduled cumulative amount; it is not a second ledger balance.
- A posted schedule is the source for the depreciation report and for the asset's current accumulated depreciation.

### `FixedAssetDisposals`

One disposal per asset (unique `AssetId`) and one journal per disposal (unique `JournalEntryId`). It stores disposal date, type, proceeds, accumulated depreciation at disposal, net book value, signed gain/loss, proceeds/gain/loss accounts, journal link, reason, actor, and timestamps. Checks require non-negative proceeds/accumulated/book value and `GainLoss = Proceeds - NetBookValue`.

## Lifecycle

```text
Draft
  -> capitalisasi (manual journal or existing purchase-invoice journal)
Active
  -> depreciation posted
FullyDepreciated
  -> disposal (sale, write-off, retirement)
Disposed

Active/FullyDepreciated
  -> manual capitalization reversal (only when no posted depreciation and no disposal)
Reversed
```

There is no delete endpoint for assets, schedules, or disposals. Draft assets and schedule rows can be replaced only while still Draft/unposted; posted journals are never edited or deleted. Corrections to posted data use reversal journals where the module supports them, or disposal; historical journals remain in the ledger.

## Numbering and creation

Asset numbers use `FA-{yyyy}-{6digit}`, where the year is the acquisition-date year. The number is allocated inside the same database transaction as the Draft insert from the existing `TransactionSequences` allocator. A unique-code race is mapped to HTTP 409; the number is not editable.

Creation validation:

- Asset name is required and at most 200 characters; optional description/location/serial/supplier reference lengths are enforced.
- Acquisition date is required.
- Acquisition cost must be positive, have at most two decimals, and be greater than zero.
- Residual value must be between zero and acquisition cost with at most two decimals.
- Useful life must be `1..1200` months.
- Only `StraightLine` is accepted.
- The category must exist and be active.
- Effective accounts are resolved from explicit request values or category defaults and must all pass the type/active/non-header rules.
- For a purchase-invoice source, a Posted purchase line with an active Asset account is required, and the selected asset account must equal the invoice line account.
- Manual counterpart accounts are rejected for purchase-source assets.

The backend owns the asset code, all money values, and all schedule/book-value calculations. Clients submit acquisition inputs, not computed book values.

## Capitalization

### Manual capitalization

A manual asset is capitalized in one database transaction:

1. Validate the asset is Draft, capitalization date is not before acquisition date, acquisition data is valid, and all asset/category accounts are usable.
2. Resolve the capitalization period; it must exist and be Open.
3. Require an explicit counterpart account. It must be an active, non-header account and must not be the asset account or the accumulated-depreciation account.
4. Allocate a new `JV-{yyyy}-{6digit}` number.
5. Create one posted, balanced journal: debit asset account for the acquisition cost; credit the counterpart account for the acquisition cost.
6. Claim `Draft -> Active/FullyDepreciated` with `Status` + `UpdatedAt` optimistic concurrency.
7. Build and insert the deterministic depreciation schedule.
8. Stage audit entries and commit atomically.

The default capitalization date is the server's current date. The user may supply another date, but it must not be before the acquisition date. A zero depreciable amount (`cost - residual = 0`) capitalizes directly to `FullyDepreciated` with no schedules; the capitalization journal is still required.

### Purchase-invoice capitalization

A purchase-source asset references a posted purchase-invoice line. The line must be an Asset account with a Posted invoice and an existing journal. The capitalization step:

- Recomputes the line's net amount after proportional header-discount allocation.
- Subtracts amounts already capitalized on the same line by Active/FullyDepreciated/Disposed assets.
- Rejects an acquisition cost above the remaining line amount.
- Reuses `PurchaseInvoices.JournalEntryId` as `FixedAssets.CapitalizationJournalId`.
- Creates **no** purchase journal, no payable, and no new cash/bank transaction.

The referenced purchase invoice cannot be reversed while it has an Active, FullyDepreciated, or Disposed fixed asset. This guard keeps the purchase journal, asset capitalization link, and disposal journal consistent. A Draft asset does not block reversal; after reversal that Draft can no longer capitalize because the invoice is no longer Posted.

The capitalization date for a purchase-source asset does not need to equal the invoice date, but it must be after acquisition and in an Open fiscal period. The first depreciation month remains the month after the capitalization date.

### Capitalization guarantors

- A second capitalization cannot create a second journal/schedule set: the status+timestamp claim and unique schedule constraints both stop it.
- A manually capitalized asset creates exactly one capitalization journal.
- A purchase-source asset creates exactly zero additional purchase journals and reuses the posted invoice journal.
- A failed schedule insert rolls back the capitalization journal/link and status claim in the same transaction.

## Depreciation policy and calculation

Only straight-line depreciation is enabled. The policy is intentionally deterministic:

- **Full-month convention**: an asset is depreciated for a full month or not at all. There is no daily proration.
- **First month** is the calendar month **after** the capitalization month. An asset capitalized in January first depreciates in February.
- **Monthly amount** is `round((acquisition cost - residual value) / useful life months, 2, half away from zero)`.
- **Final period** absorbs rounding residue so the sum of posted depreciation equals exactly the depreciable amount.
- The accumulated depreciation never exceeds `cost - residual`; book value never falls below residual in a schedule built by the domain rules.
- Depreciation expense is debit; accumulated depreciation is credit.
- The module posts one journal per schedule month. A batch creates one journal per schedule and commits them in one transaction.

Worked example — cost `1,000`, residual `100`, useful life `3` months, capitalized `2026-01-15`:

| Period | Opening book value | Depreciation | Accumulated | Closing book value |
|---|---:|---:|---:|---:|
| 2026-02 | 1,000.00 | 300.00 | 300.00 | 700.00 |
| 2026-03 | 700.00 | 300.00 | 600.00 | 400.00 |
| 2026-04 | 400.00 | 300.00 | 900.00 | 100.00 |

Each posted month creates:

```text
Debit   Depreciation expense        300.00
Credit  Accumulated depreciation    300.00
```

### Schedule generation

Schedules are generated automatically during capitalization. The regeneration endpoint exists for recovery or controlled recreation:

- It refuses Draft, Reversed, and Disposed assets.
- It refuses an asset with any posted schedule.
- It deletes only unposted schedules for that asset inside a transaction, then inserts the deterministic schedule.
- Unique constraints prevent duplicate asset/month rows and double journal links.

### Posting a single schedule

Posting requires:

- The schedule is Unposted and its amount is positive.
- The asset is Active (not Draft, Disposed, or Reversed).
- A fiscal period covering the schedule month end exists and is Open.
- The schedule date is the period month end.

It allocates a journal number, creates the balanced depreciation journal, claims the schedule with `Unposted + id`, marks it Posted with the journal link/actor/timestamp, refreshes the asset status, stages audit entries, and commits atomically. If the claim loses a race, the transaction rolls back and returns 409. Posting also holds a transactional per-asset advisory lock and re-reads the schedule/asset under that lock, so a concurrent disposal or capitalization reversal cannot leave a posted depreciation row behind after its own validation.

### Batch posting

`POST /api/v1/fixed-assets/depreciation/post` posts schedules in one requested year/month:

- `scheduleIds = null` posts every Unposted schedule in that year/month.
- A non-null list posts only those IDs; each must be Unposted, in that year/month, and existent.
- Every asset must be Active, every amount positive, and the period covering the month end must be Open.
- All journals and schedule claims commit in one transaction.
- One journal is created per schedule; a repeated batch after the claims returns 400/409 and cannot duplicate journals.

### Status refresh

After posting, the backend sums posted depreciation and compares it with `cost - residual`. When the depreciable amount is reached, the asset becomes `FullyDepreciated`; otherwise it remains `Active`. The status update is conditional and updates `UpdatedAt` so it participates in the asset's optimistic concurrency token.

## Disposal and retirement

Disposal types are `Sale`, `WriteOff`, and `Retirement`. Only `Sale` may have non-zero proceeds. Disposal requires an Open fiscal period and one database transaction.

Validation and guards:

- Disposal date cannot be before capitalization.
- Asset must be Active or FullyDepreciated, must not already be disposed, and must not be Reversed.
- Proceeds must be non-negative with at most two decimals.
- A non-zero proceeds account is required when proceeds > 0; it must be an active non-header Asset account (typically cash/bank or a receivable).
- A gain account is required for a gain; a loss account is required for a loss. Accounts must be active and of the correct Revenue/Expense type.
- Accumulated depreciation must not exceed the depreciable amount, and net book value must not be below residual. A violation returns 409 and asks for data-integrity review.
- No unposted depreciation may exist before the disposal month. Post those periods first.
- No posted depreciation may exist after the disposal month end.
- Unposted schedules for the disposal month and later are deleted in the same transaction, so no depreciation is recognized on or after disposal.

Accounting entry (signed gain/loss):

```text
Debit   Proceeds account                     proceeds
Debit   Accumulated depreciation             accumulated
Debit   Loss on disposal                     loss (if any)
Credit  Asset account                        cost
Credit  Gain on disposal                     gain (if any)
```

The journal always balances. For a write-off with zero proceeds, the asset cost is credited, accumulated depreciation is debited, and the remaining book value is posted as a loss. The disposal record stores the accumulated depreciation, net book value, and gain/loss as of the disposal; those values are not recomputed later.

The proceeds account is posted directly in the disposal journal. Phase 9 does **not** create a Phase 6 cash/bank transaction, because doing so would duplicate the cash movement already represented by the proceeds journal line. If an operator needs a bank statement entry, it must be recorded through the normal cash/bank workflow with the appropriate counterpart; that is an operational choice, not an automatic Phase 9 effect.

There is no disposal reversal endpoint. Disposal is a final operational event; a correction requires an explicitly approved accounting correction outside this module rather than mutating the historical disposal journal. The original journal remains preserved. This limitation is intentional and should be included in deployment procedures.

## Manual capitalization reversal

Only a manual-source asset can be reversed through `POST /api/v1/fixed-assets/{id}/reverse`.

Allowed when:

- Asset is Active or FullyDepreciated.
- No disposal exists.
- No posted depreciation schedule exists.
- The original capitalization journal is Posted.
- A reversal date with an Open fiscal period is supplied (default: server current date).

The endpoint allocates a new journal number, builds an opposite-value posted journal, claims the asset into `Reversed`, marks the original journal Reversed, deletes all unposted schedules, stages `FixedAssetReversed`/`JournalReversed`/`JournalCreated`, and commits atomically. Purchase-source assets cannot be reversed here; the purchase invoice's own reversal path is the relevant path, and it is blocked while an active asset exists.

## Reports and dashboard

All fixed-asset reports are GET-only and read-only. They do not create adjusting entries, mutate schedules, or auto-balance anything. Currency values are returned as decimals and rendered as IDR in the client.

### Dashboard

`GET /api/v1/fixed-assets/dashboard` returns:

- Total assets (excluding Reversed), Draft/Active/FullyDepreciated/Disposed/Reversed counts.
- Total acquisition cost, accumulated depreciation, and net book value over capitalized assets.
- Current server year/month, current-month posted depreciation, pending schedule count, and pending-this-month count.
- Per-category cost/accumulated/NBV rollups.
- Eight most recently created assets.

`reversedCount` is computed from actual Reversed assets rather than assumed zero.

### Register report

`GET /api/v1/reports/fixed-assets`:

- Parameters: `asOfDate` (default server current date), `categoryId`, `status`.
- Includes only capitalized assets whose capitalization date is on/before `asOfDate`, excluding Draft and Reversed.
- Excludes an asset whose disposal date is **before** the report date; an asset disposed on the report date remains included (inclusive date semantics).
- Accumulated depreciation is summed from schedules posted with `PeriodDate <= asOfDate`.
- Returns acquisition cost, accumulated, net book value, residual, useful life, status, source type, and location, with totals.

### Depreciation report

`GET /api/v1/reports/depreciation`:

- Parameters: `startDate`, `endDate`, optional `categoryId` and `assetId`.
- Date defaults are the start of the current server year and the current server date.
- Includes both Unposted and Posted schedules in the date range so the report shows the scheduled amount versus the posted amount.
- Returns opening, depreciation, accumulated, closing book value, status, and journal link; totals include schedule count, posted/unposted count, scheduled depreciation, and posted depreciation.

### Asset movement report

`GET /api/v1/reports/asset-movements`:

- Parameters: `startDate`, `endDate`, optional `categoryId`.
- Opening cost is cost capitalized before the start date; additions are cost capitalized in the range.
- Disposals are cost disposed in the range; opening accumulated is posted depreciation before the start; period depreciation is posted in the range; depreciation removed is accumulated captured by disposals in the range.
- Closing cost/accumulated/NBV are derived, not stored.
- Assets disposed before the start are excluded from the movement rows; assets disposed after the end still appear with their period activity.

### Disposal report

`GET /api/v1/reports/asset-disposals`:

- Parameters: `startDate`, `endDate`, optional `categoryId`.
- Returns disposal rows in date order with type, proceeds, accumulated, NBV, signed gain/loss, journal, and actor.
- Totals cover proceeds and signed gain/loss for the full filter; list endpoints are paginated where applicable, while report rows are not paginated.

## API surface

All paths are under `/api/v1`. Every response uses the standard envelope and DTOs only. Reads require `Authenticated` (Administrator, Accountant, Viewer). Mutations require `AccountingWriter` plus `X-CSRF-TOKEN`. Viewer mutations return 403; anonymous reads/mutations return 401. The API is authoritative; frontend role checks are only UX. List endpoints clamp `pageSize` to 1–100.

| Method | Path | Access | Purpose |
|---|---|---|---|
| GET | `/api/v1/fixed-assets` | Authenticated | Register list; search, category/status/source/acquisition/capitalization filters, pagination |
| GET | `/api/v1/fixed-assets/dashboard` | Authenticated | Dashboard counts, category rollups, pending depreciation, recent assets |
| GET | `/api/v1/fixed-assets/purchase-lines` | Authenticated | Posted purchase lines usable as fixed assets with remaining net amount |
| GET | `/api/v1/fixed-assets/{id}` | Authenticated | Asset detail with accounts, schedules, journal links, and disposal |
| POST | `/api/v1/fixed-assets` | AccountingWriter + CSRF | Create a Draft asset; 201 + Location |
| PUT | `/api/v1/fixed-assets/{id}` | AccountingWriter + CSRF | Update a Draft asset (number immutable) |
| POST | `/api/v1/fixed-assets/{id}/capitalize` | AccountingWriter + CSRF | Capitalize Draft; manual journal or reuse purchase-invoice journal |
| POST | `/api/v1/fixed-assets/{id}/reverse` | AccountingWriter + CSRF | Reverse manual capitalization; blocked for purchase-source or posted depreciation |
| GET | `/api/v1/fixed-assets/categories` | Authenticated | Category list; search, active, pagination |
| GET | `/api/v1/fixed-assets/categories/{id}` | Authenticated | Category detail with asset count |
| POST | `/api/v1/fixed-assets/categories` | AccountingWriter + CSRF | Create category |
| PUT | `/api/v1/fixed-assets/categories/{id}` | AccountingWriter + CSRF | Update category defaults |
| PATCH | `/api/v1/fixed-assets/categories/{id}/status` | AccountingWriter + CSRF | Activate/deactivate category |
| GET | `/api/v1/fixed-assets/depreciation` | Authenticated | Schedule list; year/month/asset/category/status filters |
| POST | `/api/v1/fixed-assets/depreciation/generate/{assetId}` | AccountingWriter + CSRF | Regenerate unposted schedules when no posted schedule exists |
| POST | `/api/v1/fixed-assets/depreciation/{id}/post` | AccountingWriter + CSRF | Post one schedule |
| POST | `/api/v1/fixed-assets/depreciation/post` | AccountingWriter + CSRF | Batch post year/month, optionally selected schedule IDs |
| GET | `/api/v1/fixed-assets/disposals` | Authenticated | Disposal list; search/category/type/date filters, pagination |
| GET | `/api/v1/fixed-assets/disposals/{id}` | Authenticated | Disposal detail |
| POST | `/api/v1/fixed-assets/{id}/dispose` | AccountingWriter + CSRF | Create sale/write-off/retirement and disposal journal |
| GET | `/api/v1/reports/fixed-assets` | Authenticated | Register report |
| GET | `/api/v1/reports/depreciation` | Authenticated | Depreciation report |
| GET | `/api/v1/reports/asset-movements` | Authenticated | Asset movement report |
| GET | `/api/v1/reports/asset-disposals` | Authenticated | Disposal report |

Status codes: 200 for reads, updates, capitalization, reversal, and schedule generation/posting; 201 for asset/category create and disposal creation where a resource is created; 400 for validation, closed/missing period, invalid account, zero/negative amount, invalid range, invalid batch selection, missing counterpart, missing gain/loss account, or disposal date before capitalization; 401 anonymous; 403 Viewer or missing/invalid CSRF; 404 unknown id; 409 for lifecycle conflicts, duplicate numbers, duplicate schedules, double capitalization, duplicate disposal, posted-depreciation reversal, disposal with unposted prior depreciation/data-integrity guard, or optimistic-concurrency loss.

## Frontend routes

The Next.js client uses the existing protected shell and fixed-asset navigation. All ten routes are implemented as thin server pages wrapping client panels:

| Route | Purpose |
|---|---|
| `/fixed-assets` | Register/list, dashboard cards, filters, pagination, journal/detail links |
| `/fixed-assets/new` | Draft asset form; manual or purchase-invoice source |
| `/fixed-assets/[id]` | Asset detail; inline Draft edit, capitalize, reverse, post schedule, dispose, schedules, journal links |
| `/fixed-assets/categories` | Category list and create/edit/activate/deactivate |
| `/fixed-assets/depreciation` | Monthly schedule list and single/batch posting |
| `/fixed-assets/disposals` | Disposal list and inline detail (API detail, no separate route) |
| `/fixed-assets/reports/register` | Register report with as-of/category/status filters |
| `/fixed-assets/reports/depreciation` | Depreciation report with date/category/asset filters |
| `/fixed-assets/reports/movements` | Asset movement report |
| `/fixed-assets/reports/disposals` | Disposal report |

The UI formats money as IDR, provides loading/empty/error states, displays Viewer read-only views, and links journal references to the general-journal detail page. It does not compute authoritative book values, depreciation, gain/loss, or totals; those come from the API. The dynamic detail page wraps its client content in `Suspense` for the Next.js cache-components prerender path.

## Accounting integration and chart-of-accounts notes

- Manual capitalization: asset debit / counterpart credit.
- Depreciation: depreciation-expense debit / accumulated-depreciation credit.
- Disposal: proceeds debit, accumulated-depreciation debit, asset credit, and gain credit or loss debit.
- Reversal: opposite of the capitalization journal.

The existing chart of accounts does not require a dedicated contra-asset account type. `AccumulatedDepreciationAccountId` is an Asset account; posting depreciation credits it, so its signed asset balance becomes negative and financial reports present the contra-asset effect. This is why category/asset validation checks account types and not account names.

The optional gain and loss accounts exist because a generic chart of accounts may not contain dedicated disposal accounts. A gain uses a Revenue account; a loss uses an Expense account. If a disposal would produce a gain/loss and no account is configured, the API rejects the disposal with a validation message instead of guessing.

## Invariants and anti-duplication guards

- Asset number allocation is transactional and unique; the number never changes.
- Only Draft assets can be edited or capitalized; capitalization uses a status+`UpdatedAt` optimistic claim.
- Manual capitalization always creates exactly one journal; purchase capitalization always reuses the invoice journal and creates none.
- Purchase invoice line amounts are capped by the allocated net amount minus amounts already capitalized on that line.
- Purchase invoices with Active/FullyDepreciated/Disposed fixed assets cannot be reversed.
- A schedule is unique per asset/month; a journal is linked to at most one schedule.
- Scheduled depreciation never exceeds cost - residual; the final period absorbs rounding.
- A schedule cannot be posted twice; single and batch posting use atomic claims.
- Depreciation cannot be posted for a Disposed or Reversed asset; disposal deletes unposted future schedules and blocks unposted periods before the disposal month.
- Disposal checks accumulated depreciation against the depreciable amount and net book value against residual before posting.
- Capitalization, generation, posting, disposal, and reversal each run in a database transaction and require an Open fiscal period where a journal/accounting transition occurs.
- Draft update, capitalization, reversal, schedule generation, single posting, batch posting, and disposal acquire a transactional per-asset advisory lock (`pg_advisory_xact_lock(93001, hashtext(assetId))`). Batch posting acquires its distinct asset locks in stable order. This serializes posting against disposal/reversal and closes the check-then-write race without locking unrelated assets.
- No posted journal is edited or physically deleted; the reversal path preserves the original. Database triggers from Phase 3 continue to protect non-Draft journal lines.
- All mutations stage audit entries in the same `SaveChanges`/transaction as the data.

## Audit actions

The audit whitelist contains:

- `FixedAssetCategoryCreated`, `FixedAssetCategoryUpdated`, `FixedAssetCategoryActivated`, `FixedAssetCategoryDeactivated`
- `FixedAssetCreated`, `FixedAssetUpdated`, `FixedAssetCapitalized`, `FixedAssetReversed`
- `FixedAssetDisposed`, `FixedAssetDisposalCreated`
- `FixedAssetDepreciationGenerated`, `FixedAssetDepreciationPosted`, `FixedAssetDepreciationBatchPosted`
- Existing journal actions `JournalCreated`, `JournalPosted`, `JournalReversed` for the module-generated journals

Descriptions are server-generated and contain asset codes, invoice/journal numbers, dates, and amounts. They do not contain credentials or account secrets.

## Verification evidence

Backend:

- `dotnet build Finora.sln --no-restore` — 0 warnings, 0 errors.
- `dotnet test Finora.sln --no-build` with `FINORA_TEST_CONNECTION` pointing at isolated `finora_phase1_test` — **178 unit + 227 integration tests passed, 0 failed, 0 skipped**.
- Phase 9 unit tests: `FixedAssetRulesTests` (14 cases) — number formatting/parsing, acquisition validation, decimal precision, monthly rounding, final-period residue, book-value floor, gain/loss signs, and fully-depreciated boundary.
- Phase 9 integration tests: `Phase9FixedAssetTests` (10 tests) — category CRUD/constraints/authorization, manual capitalization journal and first-month schedule, purchase-source capitalization without a second journal, schedule generation/posting/batch/double-post guards, disposal gain and write-off/loss journals, manual reversal, reports/dashboard consistency, and authentication/CSRF/audit.
- The full suite includes all Phase 0–8 regression tests. Phase 9 test fixture cleanup includes the four new tables so older fixtures remain isolated.

Database:

- The additive migration was first applied to `finora_phase1_test`; all Phase 9 tables, indexes, and constraints were verified.
- The same migration was applied to `finora_dev` with an explicit connection string. Migration history has 9 rows; `Accounts`, `JournalEntries`, `SalesInvoices`, `PurchaseInvoices`, `FixedAssets`, and `FixedAssetCategories` were all checked at 0 rows. No reset, drop, truncate, or delete was executed.

Frontend:

- `npm run lint` — 0 problems.
- `npx tsc --noEmit` — 0 errors.
- `npm run build` — successful production build with 48 generated pages, including all ten Phase 9 routes.
- No committed browser E2E harness; no browser E2E claim is made. Route existence is verified by the build, and the frontend uses the same API contract exercised by integration tests.

## Known limitations

- Straight-line only; no declining balance, units-of-production, revaluation, impairment, or useful-life changes.
- Full-month convention with no daily proration. Disposal month depreciation is not recognized; unposted disposal-month/future schedules are removed.
- The asset's accounting accounts are snapshotted at creation/update; account deactivation after capitalization is not re-validated at every posting (the accounts were validated when the asset was set up).
- Very small depreciable amounts over long useful lives can round the monthly amount to `0.00`; such zero-value schedule rows are not postable and may make a fully amortized-by-rounding asset require manual review. Use useful lives/cost combinations that produce meaningful two-decimal monthly amounts.
- No disposal reversal endpoint or automatic cash/bank transaction for proceeds.
- No multi-company, multi-currency, tax depreciation, inventory, barcode, maintenance, insurance, or external ERP integration.
- No browser E2E automation is committed.

Phase 9 stops here. Phase 10 (period-end and closing) requires explicit approval.
