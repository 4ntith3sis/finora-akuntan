# API

Development base URL: `http://localhost:5100`. OpenAPI JSON: `/openapi/v1.json` in Development. Port 5000 can be reserved by macOS services.

| Method | Path | Purpose |
|---|---|---|
| GET | `/api/health` | API liveness; HTTP 200 when responding |
| GET | `/api/health/database` | EF Core/PostgreSQL connectivity; HTTP 200 healthy, 503 unavailable |
| GET | `/api/v1/system/info` | Non-sensitive application version/environment/runtime metadata |

Responses use `{ success, message, data, errors }`. Database failure returns 503 with a consistent error envelope; no credentials are returned. System info contains no environment variables or connection configuration.

## Authentication and authorization

Authentication uses the ASP.NET Core Identity application cookie (`HttpOnly`, `Secure`, `SameSite=Strict`, eight-hour sliding expiration). The frontend must send `credentials: "include"`. Get a request token from `GET /api/v1/auth/csrf`; include the returned `data.token` in `X-CSRF-TOKEN` on every state-changing request. Do not put credentials in browser storage. CORS is restricted to `Cors:AllowedOrigins`.

| Method | Path | Access | Purpose |
|---|---|---|---|
| GET | `/api/v1/auth/csrf` | Anonymous | Create antiforgery cookie and return request token |
| POST | `/api/v1/auth/login` | Anonymous + CSRF | Login; generic 401 on invalid account/password |
| POST | `/api/v1/auth/logout` | Authenticated + CSRF | End cookie session |
| GET | `/api/v1/auth/me` | Authenticated | Current user and roles |
| GET | `/api/v1/users` | Administrator | Search, status filter, pagination |
| GET | `/api/v1/users/{id}` | Administrator | User detail |
| POST | `/api/v1/users` | Administrator + CSRF | Create user |
| PUT | `/api/v1/users/{id}` | Administrator + CSRF | Update profile |
| PATCH | `/api/v1/users/{id}/status` | Administrator + CSRF | Activate/deactivate |
| PUT | `/api/v1/users/{id}/roles` | Administrator + CSRF | Assign roles |
| GET | `/api/v1/audit-logs` | Administrator | Filtered, paginated audit records |
| GET | `/api/v1/audit-logs/{id}` | Administrator | Audit record detail |

No public registration is available. Bootstrap uses server-side `Bootstrap:Enabled`, `Bootstrap:Email`, `Bootstrap:FullName`, and `Bootstrap:Password`; never commit password values. Login is rate-limited. Error responses do not return stack traces or passwords.

# Phase 2 — company and accounting foundation

All Phase 2 endpoints use the same `{ success, message, data, errors }` envelope, cookie authentication, and CSRF rules. Reads require the `Authenticated` policy (any of the three roles); every mutation requires the `Administrator` role plus a valid `X-CSRF-TOKEN`.

| Method | Path | Access | Purpose |
|---|---|---|---|
| GET | `/api/v1/company` | Authenticated | Read the singleton company profile |
| POST | `/api/v1/company` | Administrator + CSRF | Create the company profile (first write only) |
| PUT | `/api/v1/company` | Administrator + CSRF | Update the company profile |
| GET | `/api/v1/accounts` | Authenticated | List accounts; `search`, `type`, `active`, `header`, `sort`, `page`, `pageSize` filters |
| GET | `/api/v1/accounts/types` | Authenticated | Account type metadata with normal balances |
| GET | `/api/v1/accounts/tree` | Authenticated | Hierarchical account tree |
| GET | `/api/v1/accounts/{id}` | Authenticated | Account detail |
| POST | `/api/v1/accounts` | Administrator + CSRF | Create account (parent/header rules enforced) |
| PUT | `/api/v1/accounts/{id}` | Administrator + CSRF | Update account (system accounts rename-only) |
| PATCH | `/api/v1/accounts/{id}/status` | Administrator + CSRF | Activate/deactivate |
| POST | `/api/v1/accounts/template` | Administrator + CSRF | Initialize the 28-account template (idempotent) |
| GET | `/api/v1/fiscal-periods` | Authenticated | List periods; `year` and `status` filters |
| GET | `/api/v1/fiscal-periods/current` | Authenticated | Current monthly period, if any |
| GET | `/api/v1/fiscal-periods/{id}` | Authenticated | Period detail |
| POST | `/api/v1/fiscal-periods` | Administrator + CSRF | Create period (overlap/current/parent rules enforced) |
| PUT | `/api/v1/fiscal-periods/{id}` | Administrator + CSRF | Update period |
| PATCH | `/api/v1/fiscal-periods/{id}/status` | Administrator + CSRF | Open/close period |
| POST | `/api/v1/fiscal-periods/generate` | Administrator + CSRF | Idempotent annual parent + 12 monthly periods |

Validation failures return 400; conflicts (duplicate account code or period name, operational overlap, current-period violations, singleton violation, invalid state transition) return 409; malformed JSON and invalid enum strings return 400 through the global exception handler. Every mutation stages its audit entry so data and audit commit atomically. Phase 2 has no journal, ledger, report, or transaction endpoints.

# Phase 3 — general journal

All Phase 3 endpoints live under `/api/v1/journals` and use the same envelope, cookie authentication, and CSRF rules. Reads require `Authenticated` (any of the three roles); create/update/delete/post/reverse require the `AccountingWriter` policy (`Administrator` or `Accountant`) plus a valid `X-CSRF-TOKEN`; audit history requires `Administrator`. The list endpoint is always paginated (default sort `-journaldate`, `pageSize` maximum 100). All validation messages are in Indonesian.

| Method | Path | Access | Purpose |
|---|---|---|---|
| GET | `/api/v1/journals` | Authenticated | Paginated list; `search`, `startDate`, `endDate`, `fiscalPeriodId`, `accountId`, `status`, `createdBy`, `page`, `pageSize`, `sort` filters |
| GET | `/api/v1/journals/next-number` | Authenticated | Preview of the next journal number (`JV-{year}-{000001}`) |
| GET | `/api/v1/journals/{id}` | Authenticated | Journal detail with lines and reversal link |
| GET | `/api/v1/journals/{id}/audit-history` | Administrator | Journal-scoped audit records (`JournalCreated/Updated/Deleted/Posted/Reversed`) |
| POST | `/api/v1/journals` | AccountingWriter + CSRF | Create a Draft journal (backend allocates the number) |
| PUT | `/api/v1/journals/{id}` | AccountingWriter + CSRF | Edit a Draft (journal number is kept) |
| DELETE | `/api/v1/journals/{id}` | AccountingWriter + CSRF | Permanently delete a Draft |
| POST | `/api/v1/journals/{id}/post` | AccountingWriter + CSRF | Validate fully, then post atomically |
| POST | `/api/v1/journals/{id}/reverse` | AccountingWriter + CSRF | Reverse a Posted journal; creates the opposite Posted reversal |

Status codes: 200 (successful read/update/delete/post/reverse), 201 (created), 400 (validation, including unbalanced post), 401 (no session), 403 (role denied or missing CSRF), 404 (unknown id), 409 (state conflict such as posting a non-Draft journal, double reversal, duplicate journal number, or optimistic-concurrency loss). Full semantics, schema, and the Phase 4 note are in `docs/general-journal.md`.

# Phase 4 — general ledger and trial balance

All Phase 4 endpoints are **read-only** (GET only, no mutation, no CSRF needed) under `/api/v1` and use the same envelope, cookie authentication, and query-parameter validation as earlier phases. Access is the `Authenticated` policy: Administrator, Accountant, and Viewer may all read reports; anonymous requests receive 401. Responses are DTO-only; ledger data never leaks entities. Full calculation semantics (opening balance, normal balance, reversal inclusion, range rules) are in `docs/general-ledger-trial-balance.md`.

| Method | Path | Access | Purpose |
|---|---|---|---|
| GET | `/api/v1/general-ledger/accounts` | Authenticated | Paginated account ledger list with opening/mutations/closing; `startDate`, `endDate`, `fiscalPeriodId`, `search`, `page`, `pageSize`, `sort` |
| GET | `/api/v1/general-ledger/accounts/{accountId}` | Authenticated | Single-account ledger header (account info + period + totals) |
| GET | `/api/v1/general-ledger/accounts/{accountId}/transactions` | Authenticated | Paginated transactions with opening/running balances; `startDate`, `endDate`, `fiscalPeriodId`, `search`, `journalNumber`, `referenceNumber`, `page`, `pageSize`, `sort` (`date` ASC default, `-date` DESC) |
| GET | `/api/v1/general-ledger/accounts/{accountId}/summary` | Authenticated | Same filters; opening, total debit/credit, closing, transaction count |
| GET | `/api/v1/general-ledger/accounts/{accountId}/transactions/export` | Authenticated | CSV export of the transactions view (identical filters); UTF-8 BOM, capped rows + Saldo Awal/Saldo Akhir rows, `Content-Disposition` filename |
| GET | `/api/v1/trial-balance` | Authenticated | Trial-balance rows (`Kode`, `Nama`, `Debit`, `Kredit`) with `totalDebit`, `totalCredit`, `difference`, `period`; `startDate`, `endDate`, `asOfDate`, `fiscalPeriodId`, `accountType`, `includeZeroBalance` |
| GET | `/api/v1/trial-balance/summary` | Authenticated | Totals/difference only (same filters) |
| GET | `/api/v1/trial-balance/export` | Authenticated | CSV export of the trial balance (identical filters); UTF-8 BOM, totals + Selisih row, `Content-Disposition` filename |

Range semantics: explicit dates win; `fiscalPeriodId` fills the empty side for the ledger (both sides — transactions inside the period with opening before it) and only the report end date for the trial balance (cumulative "hingga akhir periode"). `startDate > endDate` returns 400; invalid enum values return 400 through the standard handler. Every list response carries `data`, `pagination`, and report metadata (`period` plus, for the trial balance, `totalDebit`/`totalCredit`/`difference`); there are no unpaginated transaction dumps. Draft journals are always excluded; Posted and Reversed originals plus their Posted reversals are both included. When `difference != 0` the trial balance reports the imbalance instead of hiding it — reports never write, adjust, or auto-balance. The `Content-Disposition` response header is exposed through CORS (`WithExposedHeaders`) so the browser can read the authoritative export filename.

# Phase 5 — financial statements

All Phase 5 endpoints live under `/api/v1/financial-statements` with the same envelope, cookie authentication, and CSRF rules. The two statements, their CSV exports, and the CALK read are GET-only under the `Authenticated` policy (Administrator, Accountant, and Viewer may all read; anonymous receives 401 — no other verb is registered on report routes). The three narrative-note mutations additionally require the `AccountingWriter` policy plus a valid `X-CSRF-TOKEN`. Responses are DTO-only; report numbers are computed per request from `JournalEntries.Status <> 0` and are never persisted. Full calculation semantics, the accounting equation, and worked examples are in `docs/financial-statements.md`.

| Method | Path | Access | Purpose |
|---|---|---|---|
| GET | `/api/v1/financial-statements/financial-position` | Authenticated | Laporan Posisi Keuangan (point-in-time); `asOfDate`, `fiscalPeriodId` |
| GET | `/api/v1/financial-statements/financial-position/export` | Authenticated | CSV export of the position statement (identical filters); UTF-8 BOM, filename `financial-position_{yyyy-MM-dd|akhir}.csv` |
| GET | `/api/v1/financial-statements/income-statement` | Authenticated | Laporan Laba Rugi (period); `startDate`, `endDate`, `fiscalPeriodId` |
| GET | `/api/v1/financial-statements/income-statement/export` | Authenticated | CSV export of the income statement (identical filters); UTF-8 BOM, filename `income-statement_{awal|akhir}_{awal|akhir}.csv` (dates replace `awal`/`akhir` when set) |
| GET | `/api/v1/financial-statements/notes` | Authenticated | CALK aggregate: `company`, `basis` (metode/dasar/sumberData), `accountDetails`, `label`, `notes`; `reportDate`, `fiscalPeriodId` |
| GET | `/api/v1/financial-statements/notes/{id}` | Authenticated | Single narrative note |
| POST | `/api/v1/financial-statements/notes` | AccountingWriter + CSRF | Create a narrative note (title ≤ 200, content ≤ 4000) |
| PUT | `/api/v1/financial-statements/notes/{id}` | AccountingWriter + CSRF | Update a narrative note |
| DELETE | `/api/v1/financial-statements/notes/{id}` | AccountingWriter + CSRF | Delete a narrative note |

Range semantics: explicit dates win everywhere. For the position statement `fiscalPeriodId` fills `asOfDate` with the period's **end date** (cumulative "hingga akhir periode"); for the income statement the period fills whichever of `startDate`/`endDate` is empty (full period range); for CALK it fills `reportDate`. `startDate > endDate` returns 400 and an unknown `fiscalPeriodId` returns 400 — no silent fallbacks. Status codes: 200 (reads, update, delete), 201 (created), 400 (range/period/validation errors including empty or oversized note text), 401 (no session), 403 (Viewer attempting a note mutation or missing CSRF), 404 (unknown note id). When statement totals disagree, the response reports `difference != 0` with `isBalanced: false` — reports never write, adjust, or auto-balance. Note mutations stage their audit entry (`FinancialNoteCreated/Updated/Deleted`) so data and audit commit atomically. The CSV `Content-Disposition` header remains exposed through CORS for the authoritative filename.

# Phase 6 — cash and bank management

All Phase 6 endpoints live under three groups with the same envelope, cookie authentication, and CSRF rules: `/api/v1/cash` (13 routes), `/api/v1/bank` (14 routes), and `/api/v1/bank/reconciliations` (9 routes) — 36 in total, all `.RequireAuthorization("Authenticated")` at the group. Every read is Authenticated; registry mutations additionally require `Administrator` plus a valid `X-CSRF-TOKEN`; every transaction and reconciliation mutation requires `AccountingWriter` plus CSRF (Viewer receives 403, anonymous 401). Responses are DTO-only and paginate list routes (`page`, `pageSize` ≤ 100). Bank numbers are never echoed: responses carry `accountNumberMasked` (`****1234`) only. Transaction numbers are allocated server-side from `TransactionSequences` in the `{prefix}-{year}-{6digit}` shape. Semantics, the statement sign convention, and the reconciliation blockers are documented in `docs/cash-bank-management.md`.

| Method | Path | Access | Purpose |
|---|---|---|---|
| GET | `/api/v1/cash/accounts` | Authenticated | List cash accounts (search, active filter, pagination) |
| GET | `/api/v1/cash/accounts/{id}` | Authenticated | Single cash account with its COA |
| POST | `/api/v1/cash/accounts` | Administrator + CSRF | Register a COA leaf as a cash account (unique, disjoint from bank registry) |
| PUT | `/api/v1/cash/accounts/{id}` | Administrator + CSRF | Update label/description; COA remap allowed only with zero transactions |
| PATCH | `/api/v1/cash/accounts/{id}/status` | Administrator + CSRF | Activate/deactivate (status-only, no delete) |
| GET | `/api/v1/cash/transactions` | Authenticated | List cash transactions (kind/status/date/search filters, pagination) |
| GET | `/api/v1/cash/transactions/{id}` | Authenticated | Single cash transaction with journal reference |
| PUT | `/api/v1/cash/transactions/{id}` | AccountingWriter + CSRF | Edit a Draft transaction (Posted → 409, use reversal) |
| DELETE | `/api/v1/cash/transactions/{id}` | AccountingWriter + CSRF | Delete a Draft transaction (Posted → 409) |
| POST | `/api/v1/cash/transactions/{id}/post` | AccountingWriter + CSRF | Draft → Posted: builds the Phase 3 journal in one transaction (number was allocated at creation) |
| POST | `/api/v1/cash/transactions/{id}/reverse` | AccountingWriter + CSRF | Posted → Reversed via a balancing reversal journal |
| POST | `/api/v1/cash/receipts` | AccountingWriter + CSRF | Create a cash receipt as Draft (`CR-{year}-{6digit}`) |
| POST | `/api/v1/cash/payments` | AccountingWriter + CSRF | Create a cash payment as Draft (`CP-{year}-{6digit}`) |
| GET | `/api/v1/bank/accounts` | Authenticated | List bank accounts (masked numbers only) |
| GET | `/api/v1/bank/accounts/{id}` | Authenticated | Single bank account with its COA |
| POST | `/api/v1/bank/accounts` | Administrator + CSRF | Register a COA leaf as a bank account (name, 8–34-digit number stored raw, echoed masked) |
| PUT | `/api/v1/bank/accounts/{id}` | Administrator + CSRF | Update bank details; COA remap allowed only with zero transactions |
| PATCH | `/api/v1/bank/accounts/{id}/status` | Administrator + CSRF | Activate/deactivate (status-only, no delete) |
| GET | `/api/v1/bank/transactions` | Authenticated | List bank transactions (kind/transfer/status/date filters, pagination) |
| GET | `/api/v1/bank/transactions/{id}` | Authenticated | Single bank transaction with counterpart/transfer sides and journal reference |
| PUT | `/api/v1/bank/transactions/{id}` | AccountingWriter + CSRF | Edit a Draft simple transaction (transfers: delete and recreate instead) |
| DELETE | `/api/v1/bank/transactions/{id}` | AccountingWriter + CSRF | Delete a Draft transaction (Posted → 409) |
| POST | `/api/v1/bank/transactions/{id}/post` | AccountingWriter + CSRF | Draft → Posted with journal; transfers also stage `BankTransferPosted` |
| POST | `/api/v1/bank/transactions/{id}/reverse` | AccountingWriter + CSRF | Posted → Reversed via a balancing reversal journal |
| POST | `/api/v1/bank/receipts` | AccountingWriter + CSRF | Create a bank receipt as Draft (`BR-{year}-{6digit}`) |
| POST | `/api/v1/bank/payments` | AccountingWriter + CSRF | Create a bank payment as Draft (`BP-{year}-{6digit}`) |
| POST | `/api/v1/bank/transfers` | AccountingWriter + CSRF | Create a transfer Draft (`TR-{year}-{6digit}`) for kas→bank, bank→kas, or antar-bank |
| GET | `/api/v1/bank/reconciliations` | Authenticated | List reconciliations (bank, status filters, pagination) |
| GET | `/api/v1/bank/reconciliations/{id}` | Authenticated | Detail: statement lines, matches, statement/internal movement, difference, blockers |
| POST | `/api/v1/bank/reconciliations` | AccountingWriter + CSRF | Create a reconciliation for a bank account and period (opening/closing statement balances) |
| PUT | `/api/v1/bank/reconciliations/{id}` | AccountingWriter + CSRF | Edit a Draft/InProgress reconciliation (Completed → 409) |
| POST | `/api/v1/bank/reconciliations/{id}/statement-lines` | AccountingWriter + CSRF | Add a statement line (deposit = Credit, withdrawal = Debit, exactly one side) |
| DELETE | `/api/v1/bank/reconciliations/{id}/statement-lines/{lineId}` | AccountingWriter + CSRF | Delete an unmatched statement line |
| POST | `/api/v1/bank/reconciliations/{id}/match` | AccountingWriter + CSRF | Match a line to a candidate transaction — exact amount and direction |
| POST | `/api/v1/bank/reconciliations/{id}/unmatch` | AccountingWriter + CSRF | Cancel a match |
| POST | `/api/v1/bank/reconciliations/{id}/complete` | AccountingWriter + CSRF | Complete when all six blockers are clear; the result is final |

Status codes: 200 (reads, update, delete, post, reverse, match, unmatch, complete), 201 (created), 400 (validation — amount ≤ 0 or > 2 decimals, missing period, inactive account, mismatched match, blockers on complete), 401 (no session), 403 (Viewer or Accountant attempting a registry mutation, writer attempting a registry mutation, missing CSRF), 404 (unknown id), 409 (state conflicts: non-Draft edit/delete/post, transfer edit, number conflict, a Completed reconciliation being changed or completed again). Posted transactions are never editable or deletable — the reversal endpoint is the only correction path, and it posts a balancing journal rather than touching the original.

# Phase 7 — accounts receivable and accounts payable

Phase 7 adds 29 routes across six groups with the same envelope, cookie authentication, and CSRF rules. Reads (including aging and reconciliation reports) require the `Authenticated` policy; customer/supplier mutations require `Administrator` plus CSRF; receivable/payable/payment-allocation mutations require `AccountingWriter` (Administrator or Accountant) plus CSRF. Responses are DTO-only and list routes paginate (`page`, `pageSize` ≤ 100). AR/AP numbers are allocated server-side as `AR|AP-{yyyy}-{6digit}`. Allocation never creates a journal. The subledger lifecycle, allocation invariants, aging buckets, and reconciliation semantics are documented in `docs/accounts-receivable-payable.md`.

| Method | Path | Access | Purpose |
|---|---|---|---|
| GET | `/api/v1/customers` | Authenticated | List customers with subledger aggregates; `search`, `active`, pagination |
| GET | `/api/v1/customers/{id}` | Authenticated | Customer detail with open count and outstanding |
| POST | `/api/v1/customers` | Administrator + CSRF | Create a customer (unique code, payment terms, optional AR mapping) |
| PUT | `/api/v1/customers/{id}` | Administrator + CSRF | Update customer fields/mapping (code uniqueness enforced) |
| PATCH | `/api/v1/customers/{id}/status` | Administrator + CSRF | Activate/deactivate a customer (no delete endpoint) |
| GET | `/api/v1/suppliers` | Authenticated | List suppliers with subledger aggregates |
| GET | `/api/v1/suppliers/{id}` | Authenticated | Supplier detail with open count and outstanding |
| POST | `/api/v1/suppliers` | Administrator + CSRF | Create a supplier |
| PUT | `/api/v1/suppliers/{id}` | Administrator + CSRF | Update supplier fields/mapping |
| PATCH | `/api/v1/suppliers/{id}/status` | Administrator + CSRF | Activate/deactivate a supplier |
| GET | `/api/v1/receivables` | Authenticated | List AR; `search`, `customerId`, `status`, `overdue`, `startDate`, `endDate`, pagination |
| GET | `/api/v1/receivables/{id}` | Authenticated | AR detail with accounts, status, outstanding, journal and reversal links |
| GET | `/api/v1/receivables/{id}/payments` | Authenticated | Allocation history for one receivable |
| POST | `/api/v1/receivables` | AccountingWriter + CSRF | Create an AR Draft (`AR-{year}-{6digit}`; due date defaults from terms) |
| POST | `/api/v1/receivables/{id}/post` | AccountingWriter + CSRF | Draft → Open: builds the debit AR / credit counterpart journal atomically |
| POST | `/api/v1/receivables/{id}/reverse` | AccountingWriter + CSRF | Reverse an Open, unallocated AR via a balancing journal |
| GET | `/api/v1/payables` | Authenticated | List AP; same filters as AR |
| GET | `/api/v1/payables/{id}` | Authenticated | AP detail with accounts, status, outstanding, journal and reversal links |
| GET | `/api/v1/payables/{id}/payments` | Authenticated | Allocation history for one payable |
| POST | `/api/v1/payables` | AccountingWriter + CSRF | Create an AP Draft (`AP-{year}-{6digit}`) |
| POST | `/api/v1/payables/{id}/post` | AccountingWriter + CSRF | Draft → Open: builds the debit counterpart / credit AP journal atomically |
| POST | `/api/v1/payables/{id}/reverse` | AccountingWriter + CSRF | Reverse an Open, unallocated AP via a balancing journal |
| GET | `/api/v1/payment-allocations` | Authenticated | List allocations; `paymentKind`, `receivableId`, `payableId`, `customerId`, `supplierId`, pagination |
| POST | `/api/v1/payment-allocations` | AccountingWriter + CSRF | Link a Posted cash/bank payment to one AR/AP and reduce outstanding — no journal |
| DELETE | `/api/v1/payment-allocations/{id}` | AccountingWriter + CSRF | Release an allocation, restoring outstanding/status — no journal |
| GET | `/api/v1/reports/ar-aging` | Authenticated | AR aging snapshot; `reportDate` (default today, echoed), `customerId`, pagination per customer |
| GET | `/api/v1/reports/ap-aging` | Authenticated | AP aging snapshot; `reportDate`, `supplierId`, pagination per supplier |
| GET | `/api/v1/reports/ar-reconciliation` | Authenticated | AR subledger vs GL by control account; difference shown as-is; writes `ARReconciliationReviewed` |
| GET | `/api/v1/reports/ap-reconciliation` | Authenticated | AP subledger vs GL; difference shown as-is; writes `APReconciliationReviewed` |

Status codes: 200 (reads, update, status, post, reverse, release allocation), 201 (created), 400 (validation — amount ≤ 0 or > 2 decimals, due date before transaction date, inactive party, unusable account, missing/closed period, allocation exceeding payment or outstanding, wrong party/direction/counterpart), 401 (no session), 403 (non-Administrator party mutation, Viewer/Accountant write, missing CSRF), 404 (unknown id), 409 (duplicate party code, duplicate (payment, subject) allocation, Draft/Paid/Reversed allocation target, non-Draft post, reversing a non-Open or allocated row, double reversal, number conflict). Allocation history and both reports are read-only apart from the reconciliation review audit entry; no endpoint ever adjusts a subledger balance or posts an allocation journal.

# Phase 8 — sales and purchase management

Phase 8 exposes two invoice families and two read-only summaries. All paths are under `/api/v1`; every response uses the standard `{ success, message, data }` envelope and DTOs only. Reads require the `Authenticated` policy (Administrator, Accountant, Viewer). Mutations require `AccountingWriter` and a valid CSRF token. The backend owns numbering, totals, allocation of the header discount, posting, reversal, and payment-status derivation — clients must not send computed totals.

| Method | Path | Access | Purpose |
|---|---|---|---|
| GET | `/api/v1/sales/invoices` | Authenticated | Paginated sales invoice list |
| GET | `/api/v1/sales/invoices/{id}` | Authenticated | Sales invoice detail (lines, payments, journals, actors) |
| POST | `/api/v1/sales/invoices` | AccountingWriter + CSRF | Create a Draft; returns `201 Created` + `Location` |
| PUT | `/api/v1/sales/invoices/{id}` | AccountingWriter + CSRF | Replace a Draft's header/lines; number is immutable |
| POST | `/api/v1/sales/invoices/{id}/post` | AccountingWriter + CSRF | Post a Draft; creates one AR + one multi-line journal |
| POST | `/api/v1/sales/invoices/{id}/reverse` | AccountingWriter + CSRF | Reverse a Posted invoice; creates a reversal journal |
| GET | `/api/v1/purchases/invoices` | Authenticated | Paginated purchase invoice list |
| GET | `/api/v1/purchases/invoices/{id}` | Authenticated | Purchase invoice detail |
| POST | `/api/v1/purchases/invoices` | AccountingWriter + CSRF | Create a Draft; `201 Created` + `Location` |
| PUT | `/api/v1/purchases/invoices/{id}` | AccountingWriter + CSRF | Replace a Draft's header/lines |
| POST | `/api/v1/purchases/invoices/{id}/post` | AccountingWriter + CSRF | Post a Draft; creates one AP + one multi-line journal |
| POST | `/api/v1/purchases/invoices/{id}/reverse` | AccountingWriter + CSRF | Reverse a Posted invoice |
| GET | `/api/v1/reports/sales-summary` | Authenticated | Sales summary over Posted invoices |
| GET | `/api/v1/reports/purchase-summary` | Authenticated | Purchase summary over Posted invoices |

List query parameters: `search` (invoice number, description, reference, party code/name), `customerId` or `supplierId`, `status` (`Draft|Posted|Reversed`), `paymentStatus` (`Unpaid|PartiallyPaid|Paid`), `startDate`, `endDate`, `page` (default 1), `pageSize` (default 20, clamped 1–100). Lists are ordered by invoice date then number, newest first. Detail returns ordered lines (`lineNumber`), payment allocations, the AR/AP link with derived outstanding/status, both journal links, and created/posted/reversed actor names and timestamps. `outstandingAmount` is the remaining AR/AP balance; `paymentStatus` is derived from `ReceivableStatus`/`PayableStatus` and is always `Unpaid` for Draft/Reversed documents.

Create sales request: `customerId`, `invoiceDate`, optional `dueDate`, `description`, optional `referenceNumber`, `discountAmount`, optional `receivableAccountId`, and `lines[]` where each line is `description`, `quantity`, optional `unit`, `unitPrice`, `discountAmount`, `revenueAccountId`. Create purchase request: `supplierId`, optional `supplierInvoiceReference`, `invoiceDate`, optional `dueDate`, `description`, optional `referenceNumber`, `discountAmount`, optional `payableAccountId`, and `lines[]` where each line is `description`, `quantity`, optional `unit`, `unitPrice`, `discountAmount`, `accountId`. A missing `dueDate` is resolved from the party's payment terms; a missing control account is resolved from the party's default mapping. Header discount must be between zero and the subtotal. Sales lines require active non-header Revenue accounts; purchase lines require active non-header Expense or Asset accounts. `supplierInvoiceReference` is unique per supplier when provided. Reversal accepts a JSON body `{ "reversalDate": "YYYY-MM-DD" }`; the `reversalDate` field is optional, and when it is omitted or null the invoice date is used. The reversal date must fall in an Open fiscal period.

Status codes: `200` for list/detail/update/post/reverse success; `201` for create with `Location`; `400` for validation, invalid account/party, closed period, invalid reversal date, or malformed request; `401` for anonymous; `403` for a Viewer attempting a mutation or a missing/invalid CSRF token; `404` for an unknown invoice id; `409` for a lifecycle conflict (posting a non-Draft, reversing a non-Posted invoice, reversing while allocations exist, a duplicate number, or a concurrent state change). Summary endpoints return `400` when `endDate < startDate`; otherwise `200`.

Summary query parameters: `startDate`, `endDate`, and `customerId`/`supplierId`, plus `page`/`pageSize` for the per-party list. Only `Posted` invoices with a non-null AR/AP are included. `totals`, `byPeriod`, and the `totalCustomers`/`totalSuppliers` count cover the full filter; only `byCustomer`/`bySupplier` is paginated. `paidAmount`, `partiallyPaidAmount`, and `unpaidAmount` are invoice totals grouped by the subledger status; `outstandingAmount` is the remaining balance. Period keys are `YYYY-MM`. The invoice lifecycle, worked posting/reversal entries, payment mapping, and limitations are documented in `docs/sales-purchase-management.md`.

# Phase 9 — fixed asset management

All Phase 9 endpoints use the standard envelope, cookie authentication, and CSRF rules. Reads require `Authenticated` (Administrator, Accountant, or Viewer). Every mutation requires `AccountingWriter` (Administrator or Accountant) plus a valid `X-CSRF-TOKEN`; Viewer writes return 403 and anonymous requests return 401. List endpoints clamp `pageSize` to 1–100. Asset numbers (`FA-{yyyy}-{6digit}`) and journal numbers (`JV-{year}-{6digit}`) are allocated by the backend; clients submit acquisition inputs, not authoritative totals, book values, depreciation, or gain/loss.

| Method | Path | Access | Purpose |
|---|---|---|---|
| GET | `/api/v1/fixed-assets` | Authenticated | Register list; `search`, `categoryId`, `status`, `sourceType`, `acquisitionFrom`, `acquisitionTo`, `capitalizationFrom`, `capitalizationTo`, `page`, `pageSize` |
| GET | `/api/v1/fixed-assets/dashboard` | Authenticated | Counts (including actual `reversedCount`), cost/accumulated/NBV, pending schedules, current-month depreciation, category rollups, recent assets |
| GET | `/api/v1/fixed-assets/purchase-lines` | Authenticated | Posted purchase lines usable as fixed assets with their remaining net amount; `search`/`page`/`pageSize` |
| GET | `/api/v1/fixed-assets/{id}` | Authenticated | Asset detail with accounts, schedules, journal links, and disposal |
| POST | `/api/v1/fixed-assets` | AccountingWriter + CSRF | Create a Draft asset; `201` + `Location` |
| PUT | `/api/v1/fixed-assets/{id}` | AccountingWriter + CSRF | Update a Draft asset; asset number immutable |
| POST | `/api/v1/fixed-assets/{id}/capitalize` | AccountingWriter + CSRF | Capitalize Draft; manual asset/counterpart journal or reuse the posted purchase-invoice journal |
| POST | `/api/v1/fixed-assets/{id}/reverse` | AccountingWriter + CSRF | Reverse manual capitalization; blocked for purchase-source, disposal, or posted depreciation |
| GET | `/api/v1/fixed-assets/categories` | Authenticated | Category list; `search`, `active`, `page`, `pageSize` |
| GET | `/api/v1/fixed-assets/categories/{id}` | Authenticated | Category detail with asset count |
| POST | `/api/v1/fixed-assets/categories` | AccountingWriter + CSRF | Create category with default accounts/useful life/method |
| PUT | `/api/v1/fixed-assets/categories/{id}` | AccountingWriter + CSRF | Update category defaults |
| PATCH | `/api/v1/fixed-assets/categories/{id}/status` | AccountingWriter + CSRF | Activate/deactivate category |
| GET | `/api/v1/fixed-assets/depreciation` | Authenticated | Schedule list; `year`, `month`, `assetId`, `categoryId`, `status` |
| POST | `/api/v1/fixed-assets/depreciation/generate/{assetId}` | AccountingWriter + CSRF | Regenerate unposted schedules when no schedule is posted |
| POST | `/api/v1/fixed-assets/depreciation/{id}/post` | AccountingWriter + CSRF | Post one schedule to a balanced depreciation journal |
| POST | `/api/v1/fixed-assets/depreciation/post` | AccountingWriter + CSRF | Batch post one year/month; `scheduleIds: null` posts all unposted in that month, otherwise only the listed unposted IDs |
| GET | `/api/v1/fixed-assets/disposals` | Authenticated | Disposal list; `search`, `categoryId`, `disposalType`, `startDate`, `endDate`, `page`, `pageSize` |
| GET | `/api/v1/fixed-assets/disposals/{id}` | Authenticated | Disposal detail |
| POST | `/api/v1/fixed-assets/{id}/dispose` | AccountingWriter + CSRF | Create sale/write-off/retirement plus one balanced disposal journal |
| GET | `/api/v1/reports/fixed-assets` | Authenticated | Register report; `asOfDate`, `categoryId`, `status` |
| GET | `/api/v1/reports/depreciation` | Authenticated | Depreciation report; `startDate`, `endDate`, `categoryId`, `assetId` |
| GET | `/api/v1/reports/asset-movements` | Authenticated | Opening/additions/disposals/period depreciation/closing movement report; `startDate`, `endDate`, `categoryId` |
| GET | `/api/v1/reports/asset-disposals` | Authenticated | Disposal report; `startDate`, `endDate`, `categoryId` |

Request highlights:

- Create/update accept acquisition date/cost/residual, useful life, category, optional description/location/serial/supplier reference, source type, purchase-invoice-line id (purchase source), and effective account/counterpart selections. Only `StraightLine` is accepted; residual must be `0..cost`; cost must be positive with at most two decimals; useful life is `1..1200` months.
- Manual capitalization may receive `capitalizationDate`; it must not precede acquisition, must be in an Open fiscal period, and requires an active non-header counterpart account distinct from the asset and accumulated-depreciation accounts.
- Purchase-source capitalization requires a Posted purchase line with an active Asset account; the requested cost cannot exceed the line's remaining net amount and the selected asset account must match the invoice line account. It creates no additional purchase journal.
- Posting accepts an optional date where a journal is created (capitalization/reversal/disposal defaults to the server date; depreciation uses the schedule month end). The period must exist and be Open.
- Disposal accepts `disposalDate`, `disposalType`, `proceeds`, optional `proceedsAccountId`, optional `gainOnDisposalAccountId`/`lossOnDisposalAccountId`, and `reason`. Positive proceeds require an active non-header Asset-type proceeds account; a gain requires a Revenue account and a loss requires an Expense account. Disposal date must not precede capitalization.
- Depreciation posting rejects a non-Unposted schedule, a non-Active asset, a non-positive schedule amount, or a non-Open/missing period. Batch posting rejects any selected schedule outside the requested year/month or not Unposted. Posting cannot duplicate a journal because schedule claims and unique journal links are enforced in one transaction.

Status codes: `200` for reads, successful updates, capitalization, reversal, schedule generation/posting, and successful post actions; `201` for asset/category create and disposal creation with a `Location`; `400` for validation, closed/missing period, invalid or inactive accounts, invalid date ranges, a non-positive schedule, a zero-value schedule, missing counterpart, missing gain/loss/proceeds account, or disposal date before capitalization; `401` anonymous; `403` Viewer mutation or missing/invalid CSRF; `404` unknown asset/category/schedule/disposal; `409` for lifecycle conflicts, duplicate asset/schedule numbers, double capitalization/posting, posted-depreciation reversal, purchase-invoice reversal with an active asset, disposal with unposted prior depreciation or posted future depreciation, accumulated depreciation above the depreciable amount, NBV below residual, or an optimistic-concurrency loss.

Report semantics: the register report includes capitalized assets through the inclusive `asOfDate`, excludes Draft/Reversed assets and assets disposed strictly before that date, sums only Posted schedules through the date, and returns per-row and total cost/accumulated/NBV. The depreciation report includes both Unposted and Posted schedules in the given range, with scheduled versus posted totals and journal links. The movement report computes opening cost/accumulated before the start, additions and disposal cost in range, period depreciation, depreciation removed by disposals, and derived closing cost/accumulated/NBV. The disposal report returns proceeds/accumulated/NBV/signed gain or loss and journal/actor references. Reports are read-only and create no adjusting entries. Detailed lifecycle, journals, worked examples, and limitations are in `docs/fixed-asset-management.md`.

# Phase 10 period-end & closing

Monthly period-end routes are grouped under `/api/v1/period-end`; annual routes under
`/api/v1/year-end`. All reads require `Authenticated`. Start/validate/submit/adjustment mutations
require `AccountingWriter` plus CSRF; approve/close/reopen and year-end settings require
`Administrator` plus CSRF. The backend owns all checklist values, validation statuses, workflow
transitions, closing records, and audit writes.

| Method | Path | Access | Purpose |
|---|---|---|---|
| GET | `/api/v1/period-end` | Authenticated | Dashboard: periods with workflow/closing state, stale/final status, filters |
| GET | `/api/v1/period-end/{periodId}` | Authenticated | Period detail: workflow, latest validation, closing history, adjustment count |
| GET | `/api/v1/period-end/{periodId}/checklist` | Authenticated | Latest checklist snapshot with actual/expected/difference/message/reference |
| GET | `/api/v1/period-end/{periodId}/validations` | Authenticated | Validation history, newest first |
| GET | `/api/v1/period-end/{periodId}/adjustments` | Authenticated | Adjustment journals linked to the period |
| GET | `/api/v1/period-end/{periodId}/report` | Authenticated | Read-only closing report with final validation and checklist |
| GET | `/api/v1/period-end/history` | Authenticated | Closing history across periods |
| GET | `/api/v1/period-end/reopenings` | Authenticated | Reopened closing records |
| GET | `/api/v1/period-end/history/{closingId}` | Authenticated | Closing/reopening detail with references |
| POST | `/api/v1/period-end/{periodId}/start` | AccountingWriter + CSRF | Create/resume workflow; `NotStarted → InProgress` |
| POST | `/api/v1/period-end/{periodId}/validate` | AccountingWriter + CSRF | Run and persist a fresh backend validation snapshot |
| POST | `/api/v1/period-end/{periodId}/submit` | AccountingWriter + CSRF | `InProgress → ReadyForReview` |
| POST | `/api/v1/period-end/{periodId}/adjustments` | AccountingWriter + CSRF | Create a Draft adjustment journal plus period link |
| POST | `/api/v1/period-end/{periodId}/approve` | Administrator + CSRF | `ReadyForReview → ReadyToClose` |
| POST | `/api/v1/period-end/{periodId}/close` | Administrator + CSRF | Fresh final validation + atomic period close |
| POST | `/api/v1/period-end/{periodId}/reopen` | Administrator + CSRF | Controlled reopen with mandatory reason; history preserved |
| GET | `/api/v1/year-end` | Authenticated | Annual dashboard with profit/loss, closing state, stale status |
| GET | `/api/v1/year-end/{fiscalYearId}` | Authenticated | Annual detail: setting, profit, latest validation, closings |
| GET | `/api/v1/year-end/{fiscalYearId}/validations` | Authenticated | Annual validation history |
| GET | `/api/v1/year-end/{fiscalYearId}/report` | Authenticated | Read-only year-end closing report |
| GET | `/api/v1/year-end/history` | Authenticated | Annual closing history |
| GET | `/api/v1/year-end/settings` | Authenticated | Current retained-earnings configuration |
| PUT | `/api/v1/year-end/settings` | Administrator + CSRF | Configure active non-header Equity retained-earnings account |
| POST | `/api/v1/year-end/{fiscalYearId}/start` | AccountingWriter + CSRF | Start annual workflow |
| POST | `/api/v1/year-end/{fiscalYearId}/validate` | AccountingWriter + CSRF | Persist annual Y/Z validation |
| POST | `/api/v1/year-end/{fiscalYearId}/submit` | AccountingWriter + CSRF | Submit for annual review |
| POST | `/api/v1/year-end/{fiscalYearId}/approve` | Administrator + CSRF | Approve annual closing |
| POST | `/api/v1/year-end/{fiscalYearId}/close` | Administrator + CSRF | Atomic close + closing journal |
| POST | `/api/v1/year-end/{fiscalYearId}/reopen` | Administrator + CSRF | Reopen annual period and reverse closing journal |

Workflow payloads accept `reason` where required (`reopen`) and optional notes where supported by
the DTO. Adjustment payloads carry `journalDate`, `description`, mandatory `referenceNumber`, and at
least two lines with account/debit/credit; the journal is created as Draft and must be posted via
the normal journal endpoint. Year-end settings accept `retainedEarningsAccountId` only; account
type, active status, and non-header status are revalidated on the backend.

Status codes: `200` for successful reads/mutations; `201` for adjustment creation; `400` for invalid
transition/payload, missing reason/reference,
unbalanced or short adjustment, invalid account, monthly periods not closed, or year-end period not
applicable; `401` anonymous; `403` Viewer/role violation or missing/invalid CSRF; `404` unknown
period/closing; `409` for duplicate/stale close, workflow not in `ReadyToClose`, stale validation,
already-closed period, duplicate active closing, or a concurrent transition loss.

Validation semantics: every snapshot contains eight monthly areas A–H (plus Y/Z for year-end),
`overallStatus` (`Passed`/`Warning`/`Failed`), counts, `dataHash`, and `isValidationStale`.
Warnings do not block; failed blockers do. Close always reruns validation in the closing
transaction. The adjustment journal, closing reports, history, dashboard, and year-end report are
read-only projections; no route returns client-computed totals. The legacy fiscal-period status
PATCH remains available and is not replaced by these routes. Detailed workflow, accounting
examples, and limitations are in `docs/period-end-closing.md`.
