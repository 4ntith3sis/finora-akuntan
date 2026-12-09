# Period-End & Closing (Phase 10)

Phase 10 adds monthly period-end closing and annual fiscal-year closing on top of the existing
Fiscal Period, General Journal, General Ledger, Trial Balance, Financial Statements, AR/AP,
Sales/Purchase, Fixed Asset, authorization, CSRF, and audit systems. It does **not** introduce a
parallel accounting engine: every figure is derived from the same posted journals and the same
fiscal periods used by Phases 2–9.

## Source of truth and scope

- `FiscalPeriods.Status` remains the operational source of truth. A period is postable only while
  it is `Open`; closing a period changes it to `Closed`.
- `PeriodEndWorkflows` records the review lifecycle. Its status never overrides the Fiscal Period.
- Closing is explicit and atomic. There is no automatic closing on a date boundary, no automatic
  accrual, and no automatic adjustment journal.
- Closing only locks the selected monthly period or annual fiscal period. It does not run
  depreciation, post drafts, create sales/purchase entries, or recognize accruals.
- Existing opening balances are not recreated. The repository has no opening-balance journal
  mechanism; Phase 10 therefore creates no opening journal and cannot double-count an opening
  balance. Fiscal-period opening figures remain derived from posted journals before the period.

## Workflow state machine

Monthly and year-end workflows use the same six states:

`NotStarted → InProgress → ReadyForReview → ReadyToClose → Closed → Reopened`

Transitions are validated on the backend by `PeriodEndRules`. Stages cannot be skipped, a close
request cannot jump directly from `NotStarted`, a second close is rejected, and every accepted
transition is written to the audit log in the same transaction as the workflow change. `Reopened`
is a historical workflow state; reopening also records a separate closing-history row rather than
deleting the previous closing record.

## Backend validation engine

`PeriodEndValidationService` is the only producer of checklist results. The client never submits
validation values. A snapshot stores actual/expected values, difference, message, reference,
sort order, evaluation timestamp, actor, and the overall result.

Checklist areas:

| Area | Scope | Blocker examples | Warning examples |
|---|---|---|---|
| A | General Journal | Unbalanced posted journal; posted journal in a closed period; broken journal/period link | Draft journal awaiting review |
| B | Cash/Bank & reconciliation | Completed reconciliation with a non-zero difference | Draft/InProgress reconciliation |
| C | Accounts Receivable | Subledger-vs-GL difference; reversed AR with non-zero outstanding | Draft AR |
| D | Accounts Payable | Subledger-vs-GL difference; reversed AP with non-zero outstanding | Draft AP |
| E | Sales & Purchase | Posted invoice missing its AR/AP or journal link; reversed invoice with an inconsistent link | Draft invoice |
| F | Fixed Assets | Capitalization/depreciation/disposal without a journal; depreciation after disposal; accumulated depreciation above the depreciable amount; register-vs-GL difference | Draft asset or unposted depreciation schedule |
| G | Trial Balance | Debit/credit totals differ | — |
| H | Financial Statements | Statement/equation imbalance | — |
| Y | Year-end only | Monthly periods not closed; retained-earnings account invalid | — |
| Z | Year-end only | Closing journal cannot be formed / configured equity invalid | — |

Status meanings: `Pending` is an unevaluated row, `Passed` has no difference, `Warning` does not
prevent closing, and `Failed` blocks closing when `IsBlocker` is true. A failed warning is still a
warning; a blocker is never silently downgraded. `OverallStatus` is `Failed` if any blocker
failed, `Warning` if only warnings remain, otherwise `Passed`.

The validation hash covers area code, status, actual value, difference, and reference. Message text,
expected value, and display sort order are not part of the hash; this is a known scope limitation.
A stored snapshot is reported as stale when the current hash differs, so an old `Passed` result
cannot be used after the underlying data changes. Close always performs a **fresh final validation inside
the closing transaction**; a stale or failed final result leaves the workflow and Fiscal Period
unchanged. Validation history is retained and exposed read-only.

## Adjustment journals

Adjustments use the existing Phase 3 General Journal lifecycle:

1. `POST /api/v1/period-end/{periodId}/adjustments` creates a **Draft** journal plus a
   `PeriodEndAdjustment` link.
2. The journal is edited and posted through the existing journal endpoints
   (`Draft → Posted`), not through a special posting path.
3. A posted adjustment is corrected only through the existing reversal/replacement workflow.

The adjustment form/backend require a description, a reference, at least two lines, equal debit
and credit totals, active non-header accounts, and a date inside an Open fiscal period. A missing
reference, fewer than two lines, and unbalanced totals are rejected before insert. Adjustments do
not create automatic accruals or modify subledger balances directly.

## Monthly closing transaction

`PeriodEndOperations.ClosePeriodAsync` runs in one database transaction:

1. Lock the Fiscal Period row and re-read the workflow.
2. Require the approved (`ReadyToClose`) workflow state and an Open period.
3. Run fresh final validation.
4. Insert the active `PeriodEndClosing` row with actor, timestamp, final-validation reference,
   closing type, and status.
5. Set the workflow to `Closed` and the Fiscal Period to `Closed`.
6. Stage the `PeriodEndValidated`, `PeriodClosed`, and related audit rows.
7. Commit all rows together.

Any failure rolls back the closing row, workflow change, Fiscal Period change, and audit rows.
Concurrent close requests are serialized by the period row lock and the unique active-closing
index; exactly one closing can be created. Posting also locks the same Fiscal Period row through
the database trigger, so a concurrent posted journal cannot slip into a period after it closes.

## Closed-period enforcement

A Closed period rejects accounting writes from all modules, not only period-end. Service/API guards
cover the following paths:

- General Journal create/update/post/reversal;
- cash and bank transaction posting;
- AR/AP recognition and reversal;
- sales/purchase invoice posting and reversal;
- fixed-asset capitalization, depreciation posting, and disposal;
- period-end adjustment creation.

Services validate the period state before writing. In addition, the additive migration installs
`TR_JournalEntries_GuardPostedPeriod`: before a non-Draft journal insert or a status/period change,
the trigger locks the target `FiscalPeriods` row and raises an exception if it is not Open. This
is the database-level backstop for the posting-vs-close race.

## Year-end closing

Year-end is separate from monthly closing and operates on the annual fiscal period:

- All monthly periods in the fiscal year must already be closed (`Y` check).
- The retained-earnings account is configured by an Administrator through
  `PUT /api/v1/year-end/settings`; it must be an active, non-header Equity account and is validated
  against `AccountType`/COA, never selected by a hardcoded account id or name.
- The closing journal closes revenue and expense balances into the configured retained-earnings
  account. Profit is computed without absolute-value masking: a loss produces an Equity **debit**
  and a negative reported net profit, while a profit produces an Equity **credit**.
- The journal is created as a normal posted Phase 3 journal with reference
  `YEAR-END-{year}` inside the same transaction that closes the annual Fiscal Period.
- Only one active annual closing is allowed. A second close is rejected.
- Profit computation for the dashboard and year-end report excludes closing and reversal
  journals, so the reported operating result remains the real pre-closing result after close or
  reopen. Regular financial statements still include closing journals as ordinary posted data.

The year-end sequence is `start → validate → submit → approve → close`. Closing requires the same
`ReadyToClose` state as monthly closing and a fresh final validation. Audit actions include
`YearEndValidated`, `YearEndClosed`, `ClosingJournalCreated`, and `PeriodClosed`.

## Controlled reopening

Only an Administrator can reopen, and only a currently active closing can be reopened. The request
requires a mandatory bounded reason and an explicit confirmation. Reopening:

- records the previous closing as `Reopened` rather than deleting it;
- stores actor, timestamp, previous-closing reference, and reason;
- reopens the Fiscal Period;
- never deletes closing history and never deletes the closing journal.

For year-end, the existing posted closing journal is reversed through the existing journal
reversal semantics, and the reversal journal id is stored on the closing record. Monthly reopening
does not automatically reopen child monthly periods of a year-end close; this is an intentional
safe limitation. Reopening does not erase historical journals or reports.

## Data model (migration `20261208003342_Phase10PeriodEnd`)

The migration is additive: six new tables, their indexes/constraints, and one trigger/function.
No existing table, column, row, or historical journal is dropped or rewritten.

- `PeriodEndWorkflows` — one row per fiscal period; six-state status, actor/timestamp fields for
  start/submit/approve/close, latest-validation id/hash/time.
- `PeriodEndValidations` — validation snapshots: year-end flag, final flag, overall status,
  passed/warning/failed counts, data hash, actor, run time.
- `PeriodEndChecklistResults` — one row per area per validation, with status, blocker flag,
  actual/expected/difference/message/reference, sort order, evaluation timestamp.
- `PeriodEndAdjustments` — link from a period to a Draft/posted adjustment journal; unique journal
  link.
- `PeriodEndClosings` — closing history for monthly/year-end closes, active/reopened status,
  final validation, closing/reversal journal references, close/reopen actors and timestamps,
  reopen reason.
- `YearEndClosingSettings` — singleton retained-earnings account configuration with actors and
  timestamps.

Constraints include workflow status range, validation count/status ranges, checklist status range,
active-closing uniqueness per period/type, unique closing/reversal journal links, unique workflow
per period, and required reopen metadata. The `Closed`/active check constraint ensures a closing
row cannot be both active and reopened.

The migration's standard `Down` only drops the six Phase 10 tables and the trigger/function; it was
not executed. `finora_dev` contains the migration in its history with all six Phase 10 tables
present at zero rows and prior Phase 1–9 data unchanged.

## API surface

All reads require `Authenticated`; mutation permissions are enforced by backend policies.

| Method | Path | Access |
|---|---|---|
| GET | `/api/v1/period-end` | Authenticated |
| GET | `/api/v1/period-end/{periodId}` | Authenticated |
| GET | `/api/v1/period-end/{periodId}/checklist` | Authenticated |
| GET | `/api/v1/period-end/{periodId}/validations` | Authenticated |
| GET | `/api/v1/period-end/{periodId}/adjustments` | Authenticated |
| GET | `/api/v1/period-end/{periodId}/report` | Authenticated |
| GET | `/api/v1/period-end/history` | Authenticated |
| GET | `/api/v1/period-end/reopenings` | Authenticated |
| GET | `/api/v1/period-end/history/{closingId}` | Authenticated |
| POST | `/api/v1/period-end/{periodId}/start` | AccountingWriter + CSRF |
| POST | `/api/v1/period-end/{periodId}/validate` | AccountingWriter + CSRF |
| POST | `/api/v1/period-end/{periodId}/submit` | AccountingWriter + CSRF |
| POST | `/api/v1/period-end/{periodId}/adjustments` | AccountingWriter + CSRF |
| POST | `/api/v1/period-end/{periodId}/approve` | Administrator + CSRF |
| POST | `/api/v1/period-end/{periodId}/close` | Administrator + CSRF |
| POST | `/api/v1/period-end/{periodId}/reopen` | Administrator + CSRF |
| GET | `/api/v1/year-end` | Authenticated |
| GET | `/api/v1/year-end/{fiscalYearId}` | Authenticated |
| GET | `/api/v1/year-end/{fiscalYearId}/validations` | Authenticated |
| GET | `/api/v1/year-end/{fiscalYearId}/report` | Authenticated |
| GET | `/api/v1/year-end/history` | Authenticated |
| GET | `/api/v1/year-end/settings` | Authenticated |
| PUT | `/api/v1/year-end/settings` | Administrator + CSRF |
| POST | `/api/v1/year-end/{fiscalYearId}/start` | AccountingWriter + CSRF |
| POST | `/api/v1/year-end/{fiscalYearId}/validate` | AccountingWriter + CSRF |
| POST | `/api/v1/year-end/{fiscalYearId}/submit` | AccountingWriter + CSRF |
| POST | `/api/v1/year-end/{fiscalYearId}/approve` | Administrator + CSRF |
| POST | `/api/v1/year-end/{fiscalYearId}/close` | Administrator + CSRF |
| POST | `/api/v1/year-end/{fiscalYearId}/reopen` | Administrator + CSRF |

The legacy `PATCH /api/v1/fiscal-periods/{id}/status` remains for compatibility; Phase 10 adds the
stricter workflow endpoints alongside it. Mutation responses return Indonesian messages and
appropriate `400/401/403/404/409` codes. Viewer reads are allowed; Viewer mutations are rejected
by the backend even if a client control is bypassed.

## Audit actions

The audit whitelist includes `PeriodEndStarted`, `PeriodEndValidated`,
`PeriodEndSubmittedForReview`, `PeriodEndApproved`, `PeriodClosed`, `AdjustmentJournalCreated`,
`YearEndValidated`, `YearEndClosed`, `PeriodReopened`, and `ClosingJournalCreated`, plus the
year-end setting update. Audit rows are staged with the corresponding data change so a failed
transaction leaves no misleading audit event. Phase 10 did not add a separate audit append-only
test; existing audit immutability behavior remains covered by earlier phases.

## Frontend

Routes:

- `/period-end`
- `/period-end/[periodId]`
- `/period-end/[periodId]/checklist`
- `/period-end/[periodId]/adjustments`
- `/period-end/history`
- `/period-end/history/[closingId]`
- `/year-end`
- `/year-end/[fiscalYearId]`

The pages read only backend data; there is no mock data. The UI distinguishes blockers from
warnings, shows actual/expected/difference and references, requires confirmation for
approve/close/reopen, and exposes loading, empty, error, and success states. Viewer accounts see a
read-only shell with no mutation controls. The protected shell links both new modules.

## Verification and limitations

See `docs/TESTING.md` for the exact final counts and commands. Phase 10 adds six unit tests in
`PeriodEndRulesTests` and fifteen integration tests in `Phase10PeriodEndTests`, covering workflow
order/roles/CSRF, final-validation rollback, stale results, blockers/warnings across A–H, AR/AP and
fixed-asset reconciliation, adjustment lifecycle, closed-period journal and cash posting
rejection, concurrent close/validation/year-end/reopen races, profit and loss year-end closing,
reopening, and history. Full end-to-end rejection tests cover journals, cash transactions, and
asset capitalization; AR/AP, sales/purchase, depreciation, and disposal closed-period rules are
also enforced in their services and the shared posted-journal trigger, but are not all individually
exercised by a Phase 10 HTTP test.

The requested 37-topic evidence report and consolidated 30-item DoD matrix are in
[`PHASE10-AUDIT-REPORT.md`](PHASE10-AUDIT-REPORT.md).

Known limitations that are intentional rather than hidden:

- No existing opening-balance journal mechanism was found, so Phase 10 does not create one.
- Monthly reopening does not recursively reopen an annual year-end close.
- No Playwright/Puppeteer/Chrome E2E harness is committed; verification is HTTP integration tests,
  unit tests, and frontend lint/type/build gates.
- The validation hash covers the documented area/status/actual/difference/reference tuple, not
  every message or display-only field.
- A year-end closing journal is visible in regular financial statements as a normal posted journal;
  only dashboard/year-end profit calculations exclude closing/reversal journals.
- Fixed-asset depreciation/disposal closure is enforced in service code and the posted-journal
  trigger; Phase 10's integration suite directly exercises capitalization rejection and service
  guard paths rather than a browser E2E flow.
