# KAN-71 · Protected audit review

[US14 / KAN-42](https://enterprisesystems-2026.atlassian.net/browse/KAN-42) · [Backend criteria](https://enterprisesystems-2026.atlassian.net/browse/KAN-71) · N01 and N05 · base `41bcba2`

## Reviewer checks

Follow [README steps 1–20](../../README.md#disposable-persistence-and-http-checks) on fresh disposable MySQL 8.4 targets. Step 19 runs [AuditReviewHttpRoundTrip](../../tests/PrescriptionManagement.Api.Tests/AuditReviewTests.cs) after the [KAN-73 fixture](KAN-73-verification.md).

```powershell
dotnet test -c Release --no-build --filter FullyQualifiedName~AuditReviewHttpRoundTrip
```

With the S009 session cookie and selected ORG context version 2, the first request is

```http
GET /api/v1/audit-events?start=2030-01-01T00:00:00Z&end=2030-01-02T00:00:00Z&action=auditReview&pageSize=2
X-Context-Version: 2
```

Expect 200, no-store, page 1, pageSize 2, totalRows 6 and E736 then E731. Append `&page=2` and send the returned `X-Audit-Cursor` to get E735 and E733. Repeat for E732 and E739. No cursor is returned on the last page. Without the action filter E734 appears between E735 and E733. The action match is exact. The interval includes start and excludes end, with up to six fractional digits.

The protected header binds the next page, last timestamp and ID, first-page count, filters and size to the cookie and context version. The initial count and page share a repeatable-read snapshot. Following pages seek strictly below the last timestamp and ID, so newer appends do not shift the page. As in KAN-73, this does not freeze backdated inserts. **Contract handoff** — W5 and shared OpenAPI need to carry this header for sequential paging. No frontend or shared contract changes here.

## Access and evidence

The [session transaction](../../src/PrescriptionManagement.Infrastructure/Persistence/GrantSelectionStore.cs) holds staff and session locks while checking the active organisation grant, reading and committing the review. The [reader](../../src/PrescriptionManagement.Infrastructure/Persistence/EfAuditReader.cs) uses only the [dedicated column grant](../../README.md#protected-audit-review). The scoped runtime writer retains INSERT only. A separate connection is necessary because runtime cannot select audit rows. Neither account needs migration privileges. No migration or snapshot change.

The [projection](../../src/PrescriptionManagement.Application/Sessions/AuditReview.cs) emits store IDs from explicit scope fields and known stock arrays. Ambiguous grant ID arrays yield no stores. It omits raw scope, always returns null targetRef and maps successful operations to allowed. A role denial now captures the selected grants before any target lookup. Older events without store evidence remain unchanged.

| Criteria | Synthetic check | Expected result |
| --- | --- | --- |
| AC1 | Anonymous, Counter S004, Manager S006, Inventory S005, stale version, ended ORG | 401, 403 for each role, 409, then 403 after grant expiry. No events, counts or cursor on refusals. Cleared active selection. |
| AC2 | Tied timestamps, filtered and unfiltered pages, current-day reviews, empty 31 days, 32 days | Exact IDs and stable totals through newer reviews. Empty page succeeds. Over-limit, invalid bounds, duplicate action, oversized page and invalid continuation return 400. |
| AC3 | Compare committed S009 success count after each page, including empty. Remove reader secret and inject review write failure separately. | Exactly one new auditReview per successful page. Both failures give 503 with no page or successful review. Synthetic private scope, target and free text stay hidden. |
| AC3 | Attempt mutations and forbidden SELECTs | HTTP PATCH and DELETE refused. Reader denied target_ref, staff accounts and audit INSERT, UPDATE and DELETE. KAN-73 verifies runtime SELECT, UPDATE and DELETE denials. |
| AC4 | Reconcile S009 login and S005 history refusal with stored IDs and correlation references. Read back S009 reviews. | Inventory B denial has action HistoryRead, outcome denied and controlled reason Invalid. Review IDs match the original records. No live session after logout. |

W5 clearing, independent acceptance, production provisioning and deployment remain unverified.

## Verified 31 December 2026

All rows above passed at the API and database layers. Locked restore, Release build with warnings as errors, EF model drift check and 30 fast tests passed. The fast run skipped the 21 disposable checks as expected. All 21 passed separately in README order on a fresh MySQL 8.4.13 instance on loopback port 35745 with TLS VerifyCA. That gives 51 distinct tests. The final run used one unchanged build throughout.

Two earlier disposable sequences on ports 35743 and 35744 also passed all 21 filters during development. The latter exercised the final review projection. These runs crossed rebuilds while the new test and contract mapping were being refined. No existing tests were changed or disabled. Each completed sequence ended with six stock movements, zero live sessions and zero bound encounters. Verified removal of test schemas, temporary accounts and instance directories. An earlier provisioning attempt stopped before schema creation due to a split loopback argument. Its instance was also removed.
