# Clean Architecture verification · KAN-103

29 December 2026 · [KAN-96](https://enterprisesystems-2026.atlassian.net/browse/KAN-96) · Combined review of KAN-99 through KAN-103 against `dev` at `ca41520`. The [KAN-97 baseline](KAN-97-regression-baseline.md) remains the historical reference. Use the [current README](../../README.md#disposable-persistence-and-http-checks) for the new EF target and ordered grants.

## Scope and results

| Work | Evidence |
| --- | --- |
| KAN-99 stock | Store-scoped summary and inventory, four roles, expiry at local midnight, warnings, invalid balances, missing medicine and empty lots. M101 on 15 January 2027 retained 15 physical and 10 usable units at A, 24 and 24 at B. |
| KAN-100 customer and medication | Matching and recheck, encounter replacement, identity and revision checks, profile refusals, history ordering and audit outage. History still queries both sources in one statement. |
| KAN-101 access | Throttle, login, replacement, expiry, logout, grant races and role scopes. Four committed workspace changes after grant checks and 14 after workspace checks. Invalid selections and failed audits withhold access. |
| KAN-102 persistence | Five migration IDs preserved. The same SDK generated identical forward SQL before and after moving EF. No pending model changes. Runtime write denials, migration replay, rollback and foreign keys verified. |
| KAN-103 verification | All 38 distinct cases passed. These include the original 35 plus missing stock data, assembly boundaries and grant selection. The generated Development OpenAPI document matched the [original snapshot](KAN-97-openapi.json) across 12 operations and 11 paths. |

## How the shared transaction works

[Project dependencies](../../README.md#solution-structure) point inward. The runtime sequence below shows the protected read path. Scoped adapters share a single `PrescriptionContext`.

```mermaid
sequenceDiagram
    participant API as Api
    participant SM as SessionManager
    participant GS as GrantSelectionStore
    participant UC as Application use case
    participant DB as MySQL
    API->>SM: Session ticket and context version
    SM->>GS: Revalidate ticket and selection
    GS->>DB: Begin, lock staff then session, load grants
    GS->>GS: Check version and domain policy
    alt Authorised
        GS->>UC: Run within the active transaction
        UC->>DB: Read through scoped storage interface
        UC-->>GS: Result or refusal
    else Denied
        GS->>GS: Withhold protected data
    end
    GS->>DB: Persist audit and commit
    GS-->>SM: Outcome
    SM-->>API: Map outcome to HTTP
```

Customer lookup clears the previous encounter in a separate committed phase before matching. Session revocation and invalid grant clearance also persist before their audit attempt. An audit outage cannot restore those permissions. Failed regular reads return no protected payload.

## Reproduction and measurements

Windows, SDK 10.0.405, EF Core 10.0.16 and MySQL 8.4.13. Run the [local commands](../../README.md#run-locally) through the test step with disposable variables unset. Locked restore and Release build passed with zero warnings or errors. Discovery found 38 cases. The first pass ran 27 and skipped the 11 disposable cases.

Run the README model and SQL commands, then `dotnet tool run dotnet-ef migrations list --no-connect -p src/PrescriptionManagement.Infrastructure -s src/PrescriptionManagement.Api --configuration Release --no-build`. The migration IDs run from SessionPersistence through StockBatches. Historical designer files retain the original entity names. The current snapshot uses Domain types.

Run all eleven [ordered filters](KAN-97-regression-baseline.md#disposable-integration-checks) separately with the README grants. The isolated loopback instance used its own CA and port 34403. The only source difference in the temporary integration copy was the port in `SessionPersistenceTests.Open`. Both schemas passed 11/11, or 22 executions. A exercised empty rollback and reapply, B forward migration without DROP. Both ended with eight original batches, no live sessions and no bound encounters. Both schemas and four temporary accounts were removed and the server stopped.

For the OpenAPI comparison, save the raw Development response read by `DevelopmentDocumentDescribesReadinessAndSessionsAsync` in a separate test copy. Compare the full JSON text with KAN-97 after normalising line endings and trimming outer whitespace.

| Probe at 1,000 rows | A p95 | B p95 | Readers per request |
| --- | ---: | ---: | ---: |
| History PT59 | 98.4 ms | 106.6 ms | 15 |
| Inventory PT55 | 128.8 ms | 112.0 ms | 11 |

Each size used 20 timed reads. Reader counts remained stable across sizes. These local observations do not establish production latency targets.

## KAN-65 handoff

The codebase is ready for the KAN-65 persistence review. Start with [MedicationMappings](../../src/PrescriptionManagement.Infrastructure/Persistence/MedicationMappings.cs), [CustomerMappings](../../src/PrescriptionManagement.Infrastructure/Persistence/CustomerMappings.cs) and the [snapshot](../../src/PrescriptionManagement.Infrastructure/Migrations/PrescriptionContextModelSnapshot.cs). Check the KAN-4 and KAN-6 backend handoffs before implementation. The one-line constraint and revision-specific product evidence remain future work.

The original logout metadata discrepancy (200 versus HTTP 204), undocumented refusals and default-listener certificate issue remain open. This run covers the in-process backend and disposable MySQL only. It does not establish frontend, deployment or full user-story acceptance.
