# KAN-65 · Verification persistence

[Story and decisions](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/main/05-development-readiness/KAN-7-Product-ID-Verification.md) · [KAN-65](https://enterprisesystems-2026.atlassian.net/browse/KAN-65) · [Reproduction and grants](../../README.md#disposable-persistence-and-http-checks) · [Tests](../../tests/PrescriptionManagement.Api.Tests/VerificationPersistenceTests.cs)

US04 / R05, AC2–3. Base `dev` at `24a1e00`. The checks exercise MySQL directly with synthetic fixtures and restricted runtime connections. No product endpoint, UI, confirmation or stock mutation was added.

## Results

Locked restore and Release build with warnings as errors passed. EF reported no model drift. Both generated migration directions were inspected. Run the [README commands and ordered filters](../../README.md#disposable-persistence-and-http-checks). The Release suite passed 27 non-database cases. All 14 ordered tests passed on each of two disposable MySQL 8.4.13 schemas (41 distinct cases in total). Both ended with 68 units, no live sessions and no bound encounters. The final runs used test-only PMS_TEST_PORT values 34565 and 34566 with separate CAs. No temporary source patch was needed. An earlier fixture assumed identity version one after a name reversal. It now reads the current version. A repeat on schema A included the competing insert probe also run on B and matching CHECKSUM TABLE results for all 19 application tables across OneLineUpgrade. The disposable instances and their data were removed.

| Check | Observed outcome |
| --- | --- |
| D1 · ID15, ID18 | A populated StockBatches schema accepted two different medicines for R61D. Preflight counted one conflict. Bypassing preflight produced MySQL 1062, preserving both rows and migration history. After removing only the injected fixture, reapply and repeat preserved the six original lines. Two connections inserting different medicines for the same new request left one line. |
| D2 · ID03–04, ID14, ID17, ID19 | The revision-two binding referenced a passing customerMatch. Audit correlation identified the derived event and the source reference identified the manual event. A missing audit actor caused rollback of flushed changes. Separate fail and unavailable records retained request, revision, assignment, UTC time and outcome. Both requests ended refused. No additional completions or changes to any of eight batches in stores A and B. |
| D3 · ID05–07, ID16, ID20 | The edit probe kept item_id, null completion fields and the historical revision-two pass. No pass qualified at revision three. M101 and M102 had opposite live flags. Existing customer tests covered identity changes and reversal, inactive registration, contact edits, stale lookup generation, workspace change and throttling. |
| D4 · ID11–12, ID14, ID21–22 | Independent READ COMMITTED connections raced pass/pass, fail/pass, edit/edit and edit/pass. Each losing probe re-read the committed state and revision and recorded denial. A lock timeout (1205) required explicit rollback. Inverting the lock order on two synthetic requests produced a deadlock victim (1213). |
| Access · ID15, ID18 | Runtime writes succeeded with the documented columns. Attempts to overwrite ownership, completion fields, evidence, audit, customer, medicine and stock data were denied. A malformed product outcome failed the check constraint separately. |

## Durable operation slot (`RequestOperationSlot`)

Migration #7 (`20261229222223_RequestOperationSlot`) adds `operation_generation`, `operation_id` and `operation_status` to `prescription_requests` with `uq_prescription_requests_operation_id`, `ck_request_operation` (parity enforcement between odd `pending` and even `committed`/`aborted`), and a `Down()` guard (`ck_unused_operation`) that refuses to drop a used fence. `RequestOperationStore` provides `Reserve`, `Inspect`, `Complete` and `Fence` under `READ COMMITTED` with `FOR UPDATE NOWAIT`.

- **Re-verification on 29 December 2026:** Locked Release build (`-warnaserror`) passed with 0 warnings/errors and no EF model drift. All **43 distinct cases** passed: **28** fast unit/in-memory tests (including `RequestOperationSlotValidatesInputBeforeDatabaseAccess`) and **15** ordered integration tests on each of two disposable MySQL 8.4 schemas (`pmsitddaa42b8cb0623e9a` and `pmsitddaa42b8cb0623e9b`, port 34568, TLS `VerifyCA`, 30/30 executions). Disposable MySQL and temp directories were removed.
- **`RequestOperationSlotRoundTrip` proved:** authority denial leaves the slot untouched; normal `Reserve -> Complete` advances generation 0 → 1 → 2 and `Inspect` still returns `Committed` after state changes; `Fence` advances generation 2 → 4 before reservation and blocks a delayed writer (`Aborted`/`Stale`); `Fence` on an in-flight reserved attempt (4 → 5 → 6) prevents a delayed `Complete` from running its callback; `FOR UPDATE NOWAIT` returns `Pending` immediately under lock contention; terminal states reject reservation; `ck_request_operation` and `Down()` (`ck_unused_operation`) reject invalid parity and rollback of used fences with MySQL 3819; 5 `requestOperation` audit events were persisted with no stock or completion changes.

## Recovery boundary

A raw status read alone still cannot prove rollback. Recovery now relies on `RequestOperationStore.Inspect` and explicit `Fence` so a delayed writer cannot cross the recovery boundary even if it had not yet reserved the slot. Do not invoke `Fence` automatically from a timeout or status read; require explicit reconciliation.

## HTTP recovery verification · 30 December 2026

The [Counter recovery contract](../../README.md#kan-63-and-kan-65--recovering-an-interrupted-write) now requires the operation ID and original version on existing-request writes. The session transaction rechecks authority for reservation and completion. The rollback rehearsal runs before the first HTTP recheck because a used generation correctly prevents downgrade.

[VerificationHttpRoundTrip](../../tests/PrescriptionManagement.Api.Tests/VerificationApiTests.cs) rejected a missing token, an admission delayed beyond a fence and a different ID using the stale version. An audit outage left the reservation pending with no product event. Status, replay and cancellation were blocked until explicit fencing. A fresh pass committed once. Inspection and fencing after commit both preserved that result. Lost-response recovery was exercised by querying the saved result from another HTTP call, without a transport fault.

KAN-69 review at `819d483` covered request and batch locks, receipt replay, pending-operation refusal, frozen line values and audit rollback. The ordered supply tests passed unchanged after the recovery fix. Locked restore, Release build with warnings as errors and EF drift check passed. All 30 fast tests and 18 ordered integration tests on each of two disposable MySQL 8.4.13 instances passed (48 distinct tests). TLS VerifyCA on ports 34721 and 34722. No temporary source changes. Both instances, accounts and schemas removed. See the [reproduction commands](../../README.md#disposable-persistence-and-http-checks).

## Handoff limits

Use the existing staff-first session and grant transaction. Acquire the request lock before customer and catalogue locks. The returned row is untracked so a stale EF instance cannot conceal the winner. Recheck authority, revision, state, active identity and current rule before any transition. Commit line, binding, outcome and audit together. The encounter foreign key validates ownership. Only a passing customerMatch may authorise a binding. The service must enforce that distinction and reject revision overflow.

The slot holds only the latest outcome. Unknown older attempts require escalation. Frontend integration and independent ID01–22 acceptance remain separate. An intervening DOB flag change that reverses between reads remains undetectable.
