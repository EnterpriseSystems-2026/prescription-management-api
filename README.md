# prescription-management-api
COMP70047 Enterprise Systems | Prescription Management System prototype | ASP.NET Core Web API

The .NET 10 backend implements all 18 `/api/v1` operations across staff sessions, workspace authorisation, customer verification, medication history, stock availability/warnings, product ID verification, atomic supply confirmation/reconciliation, prescription reporting, and protected audit review.

## Live Cloud Hosting (Free Demo Target)

| Component | Live URL / Target | Hosting & Security |
| --- | --- | --- |
| **Live API (.NET 10)** | https://prescription-management-api.onrender.com (`/health/ready`, `/swagger`, `/openapi/v1.json`) | Render Free (Docker via [Dockerfile](Dockerfile) + [render.yaml](render.yaml), auto-deploys from `main`, `ForwardedHeaders__Enabled=true`, `Swagger__Enabled=true`) |
| **Cloud Database** | Aiven for MySQL 8.4.13 (`pms_demo`, `eu-west` London) | Real MySQL 8.4 with TLS `VerifyCA` (`/etc/secrets/aiven-ca.pem`), 8 EF Core migrations (21 tables + `freeze_supplied_item` trigger), least-privilege `pms_r` runtime + `pms_r_audit` column-level reader |
| **Playwright API Suite** | [EnterpriseSystems-2026/prescription-management-e2e](https://github.com/EnterpriseSystems-2026/prescription-management-e2e) | GitHub Actions CI (42/42 API tests on disposable MySQL 8.4) + verified live against Render + Aiven |
| **Database Fixtures & CI** | [EnterpriseSystems-2026/prescription-management-db](https://github.com/EnterpriseSystems-2026/prescription-management-db) | GitHub Actions CI (21 tables + trigger + 10 reconciliation SQL queries + `_audit` grant check) |
| **Design & OpenAPI 3.1** | [EnterpriseSystems-2026/prescription-management-docs](https://github.com/EnterpriseSystems-2026/prescription-management-docs) | OpenAPI 3.1 contract, testing strategy, CI evidence, and architecture diagrams |
| **Staff Web App (Next Step)** | [EnterpriseSystems-2026/prescription-management-web](https://github.com/EnterpriseSystems-2026/prescription-management-web) (`KAN-88`, pending) | Planned on Cloudflare Workers Free (`wrangler.jsonc` + `worker.ts` reverse-proxying `/api/v1/*` to Render so `__Host-pms` cookies stay same-origin HTTPS) |

> **Next step for Web (`KAN-88`):** Build the Next.js staff UI in `prescription-management-web`, deploy via Cloudflare Workers Free pointing `API_BASE_URL` to `https://prescription-management-api.onrender.com` (forwarding `x-operation-id`, `x-operation-version`, and `x-audit-cursor` in `worker.ts`), update `Sessions__Origin` in Render to the Cloudflare Workers HTTPS origin, and enable `web-chromium` Playwright browser checks. Azure hosting (`KAN-91`/`KAN-94`) remains deferred until Azure subscription access is available.

## Solution structure

[KAN-98](https://enterprisesystems-2026.atlassian.net/browse/KAN-98) establishes four production projects in [PrescriptionManagement.slnx](PrescriptionManagement.slnx). All projects inherit .NET 10, nullable reference types, implicit usings and package locking from [Directory.Build.props](Directory.Build.props).

| Project under PrescriptionManagement | Direct project references | Intended responsibility |
| --- | --- | --- |
| Domain | None | Business rules and entities |
| Application | Domain | Use cases and interfaces for external operations |
| Infrastructure | Application, Domain | Persistence and implementations of application interfaces |
| Api | Application, Infrastructure | HTTP endpoints, middleware and dependency registration |
| Api.Tests | Api | Regression tests for the host and existing behaviour |
| Fixtures | Infrastructure | Local disposable test data tool, excluded from the API host |

Api is the startup project. Infrastructure owns the EF context, migrations and MySQL adapters. Application coordinates customer matching, verified history reads, sessions and stock through interfaces. Domain owns the entities, grant selection rules, workspace scope and stock calculations.

```mermaid
flowchart LR
    Tests[Api.Tests] --> Api
    Api --> Application
    Api --> Infrastructure
    Infrastructure --> Application
    Application --> Domain
    Infrastructure --> Domain
```

Arrows show direct project references. See [transaction flow and verification](docs/testing/KAN-103-verification.md) for runtime behaviour and the KAN-65 handoff.

Use `dotnet sln list` to check membership and `dotnet reference list --project src/PrescriptionManagement.Api` to inspect direct references. Substitute another project directory to check each row. Compare behaviour with the [KAN-97 baseline](docs/testing/KAN-97-regression-baseline.md) and [OpenAPI snapshot](docs/testing/KAN-97-openapi.json).

## Run locally

Use the repository root and .NET SDK 10.0.405. Check `dotnet --version` here. On Windows use `Get-Command dotnet` to check the executable if another installation takes precedence. The SDK pin is exact.

```powershell
dotnet dev-certs https --check --trust
dotnet tool restore
dotnet tool run dotnet-ef --version
dotnet restore --locked-mode
dotnet build -c Release --no-restore -warnaserror
dotnet test -c Release --no-build --list-tests
dotnet test -c Release --no-build
dotnet run --project src/PrescriptionManagement.Api -c Release --no-build --launch-profile Development
```

If the development certificate is missing or untrusted, run `dotnet dev-certs https --trust` on your own workstation and repeat the check. Use a second terminal while the host runs.

```powershell
Invoke-RestMethod https://localhost:7100/health/ready
Invoke-RestMethod https://localhost:7100/openapi/v1.json
```

| Request | Expected response |
|---|---|
| GET /health/ready | 200 and only `{"status":"ready"}`, with caching disabled. This checks the host only. |
| GET /openapi/v1.json | 200 in Development, 404 outside Development. Only implemented routes appear. |
| POST /health/ready | 405 with problem details and a correlation ID |
| GET /missing | 404 with problem details and a correlation ID |

Stop the host with **Ctrl+C**. If port 7100 is busy, identify the listener before stopping anything. To use an available port, append `-- --urls https://localhost:7101` to the run command and adjust both requests. If restore fails, check the SDK and NuGet connectivity before changing the committed lock files.

## Configuration and scope

- The Development launch profile binds to HTTPS on localhost. The checked-in settings contain logging levels and loopback host names. Host readiness needs no database. Sign-in requires a configured database. Never disable TLS verification to make a check pass.
- The API project has a UserSecretsId for future developer-specific settings. Use ASP.NET Core user secrets locally and a protected deployment configuration for hosted environments. Do not commit secrets or log connection strings. Never use the migration or administrator login as the application identity.
- [KAN-37](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/main/03-system-design/contracts/README.md) reserves `/api/v1` for business operations. The unversioned readiness route is operational. The generated document and framework routing errors do not implement the planned business contract or its domain error codes. The five staff session operations are implemented separately.
- [KAN-89](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/main/05-development-readiness/KAN-89-EF-MySQL.md) verified the provider independently. Infrastructure pins EF Core and Relational 10.0.16. Api retains Design 10.0.16 for startup tooling. The repository pins local dotnet-ef 10.0.16, Oracle MySql.EntityFrameworkCore 10.0.12 and MySql.Data 26.10.0. Keep the Code First history in this repository. Do not import the test model.
- The xUnit suite uses an in-memory HTTP host. Use the live requests above to check the development certificate and Kestrel separately. Disposable MySQL 8.4 tests run separately. Azure deployment remains deferred.

## KAN-43 · Staff sessions

Use HTTPS. The direct development Origin defaults to https://localhost:7100. Set Sessions__Origin to the exact trusted public origin if the scheme, host or port changes. Configure ConnectionStrings__Pms through a protected provider or user secrets, with a restricted runtime login and TLS VerifyCA or VerifyFull. Never pass secrets in command arguments. No migrations or account bootstrap run at startup.

1. GET /api/v1/session/csrf and keep the HttpOnly antiforgery cookie. Send the returned token as X-CSRF-Token with the matching Origin on POST requests.
2. POST /api/v1/session with JSON username and password. Success sets an opaque secure session cookie. Refresh the CSRF token after cookie changes. Active scope is empty and business access is denied.
3. GET /api/v1/session returns live grants and absolute UTC expiry. Polling never renews the 15-minute idle limit. POST /api/v1/session/logout revokes the current session. Clear all client state. Reconcile uncertain outcomes without restoring protected views.

The second migration adds staff_accounts. Store a unique issuer-qualified identity reference matching staff, Identity-normalised username, ASP.NET Core Identity password hash, random security stamp and enabled flag. Grant runtime SELECT only on this table. Rotate the stamp and revoke existing sessions whenever credentials or enablement change. No registration or reset API is included. Never copy test credentials to development.

The Sessions settings IdleMinutes, AbsoluteMinutes, Failures and AttemptsPerMinute default to 15, 480, 5 and 30. Throttling uses local memory and the connection address. The deployment needs shared counters, trusted proxy configuration and protected shared Data Protection keys before scaling out.

## Local synthetic profiles

Use the separate [KAN-94 loader and provisioning guide](docs/testing/KAN-94-verification.md) for a fresh disposable MySQL 8.4 database per worker. It requires the canonical v1 files, a dedicated loopback instance and independently provisioned credentials. Keep these databases separate from the ordered regression schemas below. After locked restore and Release build, run from the repository root in the provisioned worker process.

```powershell
$tool = 'tools/PrescriptionManagement.Fixtures/bin/Release/net10.0/PrescriptionManagement.Fixtures.dll'
dotnet $tool create counter 2027-01-15T09:12:43Z $Data
dotnet $tool verify
# After the worker has finished and disconnected
dotnet $tool retire
```

Select exactly one of `counter`, `access`, `reporting` or `lookup`. Use 17 January for reporting. To reset, retire the owned database and provision a fresh name and identity. No in-place reset, hosted target support or HTTP reset route.

## Disposable persistence and HTTP checks

The migrations and snapshot live in [Infrastructure](src/PrescriptionManagement.Infrastructure/Migrations). The host never migrates on startup. From the repository root after restore, check the model and review the generated SQL before using a disposable target.

```powershell
dotnet build -c Release --no-restore -warnaserror
dotnet tool run dotnet-ef migrations has-pending-model-changes -p src/PrescriptionManagement.Infrastructure -s src/PrescriptionManagement.Api --configuration Release --no-build
dotnet tool run dotnet-ef migrations script -p src/PrescriptionManagement.Infrastructure -s src/PrescriptionManagement.Api --configuration Release --no-build
dotnet test -c Release --no-build
```

Twenty-two integration tests skip without a disposable target. Run each filter separately, in order, on each fresh schema. Use a trusted local provisioning process outside the test host. Never pass the server administrator credential to the tests. Do not use pms_dev.

1. Generate a random 16-character lowercase hex run ID. Create empty utf8mb4 MySQL 8.4 schemas named `pmsit<run>a` and `pmsit<run>b` on 127.0.0.1 port 3306 or set PMS_TEST_PORT to the dedicated disposable loopback port. Require TLS and use separate temporary accounts named after each schema with suffix m for migration and r for runtime. Verify server UUID and a random account ownership marker before provisioning and cleanup.
2. For the current schema supply process-only PMS_TEST_DB, PMS_TEST_UUID, PMS_TEST_CA (trusted CA file), PMS_TEST_MIGRATOR and PMS_TEST_RUNTIME (temporary passwords). Give m CRUD, CREATE, ALTER, INDEX, REFERENCES and TRIGGER on that schema. Only a needs temporary DROP for the empty rollback test. A rehearses all eight migrations and rollback. Both schemas finish this step on migration seven for the populated upgrade checks. Run `dotnet test -c Release --no-build --filter FullyQualifiedName~ApplyToEmptySchemaTwice`. Revoke DROP immediately.
3. Give r table-level CRUD on staff, stores, staff_assignments, organisation_grants, staff_sessions and session_assignments for fixture setup. Grant only INSERT on audit_events. Run `dotnet test -c Release --no-build --filter FullyQualifiedName~VerifyRuntimeMappings`. Check for one pass per filter, then verify audit read, update, delete and schema alteration fail as r. Expect two retained events and zero sessions before the HTTP run.
4. For the HTTP run reduce r to SELECT on staff, stores, staff_assignments and organisation_grants. Add SELECT on staff_accounts and SELECT, INSERT and UPDATE on session_encounters before running any session tests. Logout and session replacement clear encounters. Remove UPDATE on session_assignments. Preserve staff_sessions CRUD and audit INSERT only. Use the same fixture and run `dotnet test -c Release --no-build --filter FullyQualifiedName~SessionHttpRoundTrip`. The test uses an in-process HTTPS test host, synthetic accounts, a controllable clock and an injected audit outage. Expect no live sessions at the end.
5. Keep the restricted grants from step 4. Run `dotnet test -c Release --no-build --filter FullyQualifiedName~GrantIntegrityRoundTrip` on the same disposable target. This uses stores A and B plus the S010 fixture. It adds S049, races overlapping grants and session writes, simulates failed audit persistence and removes its test session. Expect four committed selection events and no surviving session49 links. Never run this suite against pms_dev.
6. Keep the same runtime grants. Run `dotnet test -c Release --no-build --filter FullyQualifiedName~WorkspaceHttpRoundTrip`. Test-only routes exercise cross-store policies. Expect ten additional committed workspace changes and zero live sessions. No fixture handlers are mapped in the API.
7. For KAN-53 grant r SELECT on customers, allergies and customer_conditions, SELECT and INSERT on prescription_requests and verifications, and SELECT, INSERT and UPDATE on session_encounters. Run `dotnet test -c Release --no-build --filter FullyQualifiedName~CustomerPersistenceRoundTrip`. The migration identity loads only synthetic fixtures on this disposable schema. Expect four customers, one request and pass, zero encounter rows and no live session. Confirm runtime customer updates, verification updates/deletes, request updates and direct slot deletion are denied. Repeat on a fresh target only.
8. Run `dotnet test -c Release --no-build --filter FullyQualifiedName~OneLineUpgrade` now, before any HTTP recheck. This rehearses a conflicting second line on R101 and removes its own fixture. The migration guard forbids reversing an operation slot once used.
9. Keep these grants and the KAN-53 fixtures. Add UPDATE(operation_generation,operation_id,operation_status) on prescription_requests for the two-phase customer recheck. Run `dotnet test -c Release --no-build --filter FullyQualifiedName~CustomerHttpRoundTrip`. The test adds synthetic K51 staff and three drafts. Expect four requests in total, no live sessions and no bound encounter. Run once per fresh target.
10. Grant r SELECT only on prior_medications, medicines, request_items and completions. Check that INSERT, UPDATE and DELETE fail on each table. Before seeding medication history, run `dotnet test -c Release --no-build --filter FullyQualifiedName~ReportHttpRoundTrip` once. It uses the four K51 accounts, adds and ends a B manager grant, restores B's time zone and removes its independent report fixture. Expect no remaining medicines, completions or live sessions. Then run `dotnet test -c Release --no-build --filter FullyQualifiedName~MedicationPersistenceRoundTrip` once. It requires the KAN-51 Counter assignments at A and B. Expect two prior records, two medicines, six lines and three synthetic completions. Only two completed lines belong to C001.
11. Run `dotnet test -c Release --no-build --filter FullyQualifiedName~HistoryHttpRoundTrip --logger "console;verbosity=detailed"`. The test resets four disposable passwords, changes B to America/New_York, exercises both stores and seeds up to 1,000 prior records for C004. Check PT59 output. Verify zero live sessions and zero bound encounters.
12. Grant r SELECT only on stock_batches. Verify INSERT, UPDATE and DELETE are denied. Run `dotnet test -c Release --no-build --filter FullyQualifiedName~StockBatchRoundTrip` once. Expect eight stock rows and five medicines. Reconcile A/M101 at 15 physical and 10 eligible, B/M101 at 24 and 24 on 15 January 2027. Check that m cannot delete referenced M104.
13. With the same grants run `dotnet test -c Release --no-build --filter FullyQualifiedName~StockHttpRoundTrip --logger "console;verbosity=detailed"`. It resets the disposable passwords, grants and revokes a second store for Inventory, and exercises both GET routes with the runtime login. Only the fixture writer adds and removes the 1,000 temporary M103 batches. Check PT55 measurements, eight original batches, no active sessions and no bound encounters.
14. Add the [column grants](#kan-65--revision-specific-evidence) on this schema only. Run `dotnet test -c Release --no-build --filter FullyQualifiedName~VerificationIntegrity`, `VerificationConcurrency`, `RequestOperationSlotRoundTrip`, and `VerificationHttpRoundTrip` in order. Require InnoDB deadlock detection. Check eight unchanged batches, zero live sessions and no bound encounters.
15. Run `dotnet test -c Release --no-build --filter FullyQualifiedName~SupplyUpgrade` before changing runtime grants. Expect all eight migrations, no movements and unchanged fixture counts and stock.
16. Keep the previous runtime rights and add SELECT and INSERT on stock_movements, INSERT on completions, UPDATE(on_hand) on stock_batches and UPDATE(usable_after,medicine_name_snapshot) on request_items. Run `dotnet test -c Release --no-build --filter FullyQualifiedName~AtomicSupplyRoundTrip`. Expect three new completions, four movements, unchanged B/M101, zero live sessions and no bound encounters.
17. Keep the step 16 grants. Run `dotnet test -c Release --no-build --filter FullyQualifiedName~ConfirmationHttpRoundTrip` once. The test adds synthetic batches on the disposable schema and runs two Counter sessions. It also reconciles the [KAN-77 and KAN-75 warning cases](docs/testing/KAN-77-KAN-75-verification.md) and removes the temporary A77 replenishment batch. The manager report checks the live receipt and split-batch sale. Verify two more completions, zero live sessions and zero bound encounters.
18. Keep audit_events INSERT-only for r. Run `dotnet test -c Release --no-build --filter FullyQualifiedName~AuditOrderingRoundTrip` once. Only m reads the [KAN-73 fixture](docs/testing/KAN-73-verification.md) for reconciliation. Expect eight new events, stable pages and denied runtime SELECT, UPDATE and DELETE.
19. Keep r unchanged. Create a separate TLS user named after r with suffix `_audit` (for example `pmsit<run>ar_audit`). Include it in ownership and cleanup checks. Give it only the column grant below and set its independent random password as process-only PMS_TEST_READER. Run `dotnet test -c Release --no-build --filter FullyQualifiedName~AuditReviewHttpRoundTrip` once. This resets synthetic workspace passwords, ends S009's ORG grant and verifies that no session remains live. See [KAN-71 evidence](docs/testing/KAN-71-verification.md).
20. Clear test variables. In a finally block remove only the exact owned databases and accounts after rechecking the UUID and ownership marker. Verify removal.

### Prescription report

`GET /api/v1/reports/prescriptions` requires the HTTPS session cookie, current `X-Context-Version` and an active manager or administrator context. Omit `storeId` for all selected manager stores or the administrator's catalogue. Repeat it for a subset, for example `?storeId=A&storeId=B&from=2027-01-15&to=2027-01-15&customerId=C001&medicineId=M101`. Each date is optional and inclusive in each store's time zone. IDs match exactly. Pages start at 1 with a default size of 25 and maximum of 100.

Display the returned filters, totals and rows. Clear previous results on errors. A valid empty result returns 200 with zero totals and an empty array. Reversed dates return 422, malformed filters 400, denied scope 403 and audit failure 503. Errors contain no report rows or counts. See [KAN-81 and KAN-79 reconciliation](docs/testing/KAN-81-KAN-79-verification.md).

### Protected audit review

`GET /api/v1/audit-events` requires the protected session cookie, a selected current administrator organisation grant and `X-Context-Version`. Supply inclusive `start` and exclusive `end` in UTC, at most 31 days apart. Optional parameters are `action` (exact code), `page` (default 1) and `pageSize` (1–100, default 25). For each next page increment `page` and echo the previous response's `X-Audit-Cursor` header with unchanged filters and size. Restart at page 1 after a context change.

Provision a distinct MySQL account named `<runtime-user>_audit` on the same server and schema with REQUIRE SSL. Leave room for the suffix in the 32-character username. Supply its independent password through the secret provider as `Audit:ReaderPassword` (environment variable `Audit__ReaderPassword`). The API inherits the verified TLS and database settings from `ConnectionStrings:Pms`. Missing reader credentials disable review. Keep runtime INSERT-only on audit_events. Neither account should have schema-wide rights, inherited roles, DDL or event UPDATE/DELETE. Check effective grants before use. Substitute the actual database and restricted host below.

```sql
GRANT SELECT (event_id, at_utc, actor_staff_id, effective_role, scope_snapshot,
              action, outcome, reason, correlation_id)
ON `<schema>`.audit_events TO '<runtime-user>_audit'@'<api-host>';
```

The session role FK and single-store unique index use MySQL-specific SQL in the migration. Review them on future schema changes. Oracle 10.0.12 needs explicit binary collation in the SQL type. Check generated SQL as well as model drift.

## KAN-49 · Persistence boundaries

GrantMaintenance is for trusted provisioning with a separate database identity. Its staff row lock serialises changes and rejects overlapping periods using UTC microsecond precision. Direct SQL can bypass its interval checks. GrantSelectionStore uses the runtime account, a dedicated context and the existing KAN-45 constraints. All grant writers must follow the same staff-first locking protocol. Treat deadlocks or unknown commit outcomes as failures and reload before any retry.

## KAN-47 · Workspace selection

After login refresh antiforgery proof. Send PUT /api/v1/session/workspace with the exact Origin, X-CSRF-Token, X-Context-Version from the current session and a JSON choice such as `{"grantIds":["G1"]}`. Keep the replacement cookie and refresh proof again. Always reload after 409 staleContext. On 403 contextRevoked clear local protected state and reselect. On 401 sign in again. Never replay an uncertain change blindly.

Declare WorkspacePolicy on each protected operation. Resolve the actual resource store, request revision and encounter from trusted storage. Use the returned AuthorisedScope.Stores to limit the query before counts and pagination. For organisation-wide reports the resolver must expand the actual store list. Never infer a wildcard from an empty list. Unclassified routes under /api/v1 are denied.

The guard checks entry to an operation. Future business writes must recheck authority under their own transaction before commit and record the actual outcome. Clinical matching must bind the stored encounter to the current session, version, store, request, customer and revision. Switching invalidates previous bindings through the version change.

## KAN-53 · Customer persistence

Review the incremental script with `dotnet tool run dotnet-ef migrations script StaffCredentials CustomerPersistence -p src/PrescriptionManagement.Infrastructure -s src/PrescriptionManagement.Api --configuration Release --no-build`. The third migration adds six tables (15 including migration history). IDs and codes use explicit binary collation in the migration because this MySQL provider omits it from generated SQL when given just the collation annotation. Review future scripts before applying them.

Use tracked EF updates for identity edits, loading the customer first and saving all changes to that customer together once per transaction. Only the separate fixture writer may change customer data in this test configuration. Raw SQL or bulk updates bypass version stamping. Runtime cannot edit registrations. One slot per session retains its generation when cleared. Its five binding fields move together. The composite FK checks the event, request, revision and checking assignment. The application must still check the live grant, active registration, successful check type and outcome, current versions and expiry before allowing access. No automatic seed is included.

## Project references

[Complete project documentation and diagrams](https://github.com/EnterpriseSystems-2026/prescription-management-docs/tree/dev)

- [Assignment guide and technology decisions](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/dev/01-project-management/COMP70047-Assignment-Guide.md)
- [Pre-design review, risks and clarification questions](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/dev/02-system-analysis/Pre-Design-Review.md)
- [Business requirements, process analysis and detailed user stories](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/dev/02-system-analysis/Business-Requirements-and-User-Stories.md)
- [System analysis, user stories and sprints](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/dev/02-system-analysis/System-Analysis-and-Sprint-Plan.md)
- [Testing plan including Playwright](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/dev/04-testing/Testing-Strategy.md)
- [Codex repository instructions](AGENTS.md) and [story verification skill](.agents/skills/verify-prescription-story/SKILL.md)

## KAN-57 · Stock batch persistence

Review the fifth migration with `dotnet tool run dotnet-ef migrations script MedicationHistory StockBatches -p src/PrescriptionManagement.Infrastructure -s src/PrescriptionManagement.Api --configuration Release --no-build`. It adds one table (20 including migration history). Store only the batch balance and expiry date. The unique lot key is scoped to store and medicine. The lookup index ends with expiry and batch ID. Keep the explicit MySQL binary collation on all four text columns. This migration includes no automatic seeding or stock movements.

## KAN-61 · Medication history persistence

Inspect the fourth migration using `dotnet tool run dotnet-ef migrations script CustomerPersistence MedicationHistory -p src/PrescriptionManagement.Infrastructure -s src/PrescriptionManagement.Api --configuration Release --no-build`. It adds four tables (19 including migration history). Match parent binary collations explicitly in the SQL. Keep the existing request index on customer, state and request ID.

The snapshot check accepts a null pair or a nonblank name with a nonnegative balance. Completion time requires UTC. The fourth migration enforces one completion per request and unique request/medicine pairs. KAN-65 tightens the line constraint. KAN-69 adds the supply writer and movement reconciliation. The partial KAN-61 fixtures lack movements and remain disposable only. This migration includes no seed or stock writes.

## KAN-67 · Confirm supply and recover a receipt

For the currently authorised Counter assignment, read the request status and retain the revision and operation version. Use the [operation headers and recovery protocol](#kan-63-and-kan-65--recovering-an-interrupted-write) with the normal session cookie, current X-Context-Version, CSRF token and trusted Origin.

```http
POST /api/v1/prescriptions/{requestId}/confirm
Content-Type: application/json
X-Operation-Id: {new 32-digit GUID}
X-Operation-Version: {value from GET status}

{"expectedRevision":2}
```

The server uses the saved line. Extra fields are rejected. Set product and whole positive units through the line edit endpoint first. A successful confirmation returns 200 with the reference, request, revision, customer, store, UTC completion time and one line containing the original usable balances and warning. The transaction clears the customer binding. Reopen the customer before reading history.

If the response is lost, GET the request with current authority. A completed request includes its original receipt. Repeating the original confirmation with the saved headers and revision also returns that receipt. An unresolved operation still requires explicit reconciliation. A new revision, competing write, missing evidence, revoked authority or insufficient stock cannot produce a second supply.

The shared OpenAPI revision body and receipt shape are retained. Its header definitions still need the operation headers introduced by the recovery branch. [Test evidence](docs/testing/KAN-67-verification.md)

## KAN-69 · Atomic supply persistence

Review both directions of migration eight before the disposable rehearsal.

```powershell
dotnet tool run dotnet-ef migrations script RequestOperationSlot SupplyMovements -p src/PrescriptionManagement.Infrastructure -s src/PrescriptionManagement.Api --configuration Release --no-build
dotnet tool run dotnet-ef migrations script SupplyMovements RequestOperationSlot -p src/PrescriptionManagement.Infrastructure -s src/PrescriptionManagement.Api --configuration Release --no-build
```

The migration adds one positive deduction per item and batch pair. Foreign keys restrict removal of the source line or batch. A MySQL trigger rejects changes to a supplied line. Apply through EF so the trigger body runs as one statement. A command-line SQL client may need a custom delimiter around the trigger. Review the trigger definer and binary logging policy before deployment. MySQL commits DDL separately. Check the table, trigger and migration history after interruption. Downgrade is for empty disposable ledgers only.

Use `ISupplyStore` inside the existing authorised Counter transaction. The caller must lock staff and session first, revalidate grants and use the shared READ COMMITTED context. On failure roll back the entire transaction. Return the receipt only after commit. For an uncertain commit, recheck authority and recover by request ID and revision. The request lock serialises competing attempts and the completion key permits one receipt. Recovery uses the original item snapshot and checks movement totals. KAN-67 supplies the HTTP route.

[Persistence evidence and limitations](docs/testing/KAN-69-verification.md)

## KAN-65 · Revision-specific evidence

Before upgrading from StockBatches, inspect the foreign keys and indexes with `SHOW CREATE TABLE request_items` and run this preflight on the intended disposable schema.

```sql
SELECT COUNT(*) AS conflicting_requests
FROM (
    SELECT request_id
    FROM request_items
    GROUP BY request_id
    HAVING COUNT(*) > 1
) AS conflicts;
```

Stop on a nonzero count. Report only the count and leave every line intact. Review both directions before applying.

```powershell
dotnet tool run dotnet-ef migrations script StockBatches OneLinePerRequest -p src/PrescriptionManagement.Infrastructure -s src/PrescriptionManagement.Api --configuration Release --no-build
dotnet tool run dotnet-ef migrations script OneLinePerRequest StockBatches -p src/PrescriptionManagement.Infrastructure -s src/PrescriptionManagement.Api --configuration Release --no-build
```

The sixth migration swaps the pair key for a unique request key in one InnoDB ALTER. The medicine-first index stays in place. A conflicting insert can still race the preflight, in which case MySQL rejects the change. The reverse ALTER restores pair uniqueness. MySQL commits DDL separately from EF migration history. After an interrupted migration inspect both the actual index and history before continuing.

For the disposable KAN-65 checks only, inspect effective grants first. Keep the step 13 permissions and add the following column grants to the runtime account on the current schema.

| Table | INSERT | UPDATE |
| --- | --- | --- |
| request_items | item_id, request_id, medicine_id, units | medicine_id, units |
| prescription_requests | Existing grant | state, revision, updated_at, operation_generation, operation_id, operation_status |

Use an explicit column list when inserting a line. Preserve item_id and both null completion fields. Retain SELECT and INSERT on verifications, INSERT only on audit_events, existing encounter access and read-only medicines and stock. No runtime permission change is applied by the migration.

[Storage checks and recovery limits](docs/testing/KAN-65-verification.md) · [D1–D4 and acceptance matrix](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/main/05-development-readiness/KAN-7-Product-ID-Verification.md)


## KAN-63 and KAN-65 · Recovering an interrupted write

The Counter client must keep an attempt's identity **before sending** a line edit, customer recheck, product decision, confirmation or cancellation. Opening a new draft is unchanged. Continue to send the session cookie, X-Context-Version, trusted Origin and CSRF proof for writes.

1. Read `X-Operation-Version` from the new draft response or from `GET /api/v1/prescriptions/{requestId}`. Keep that exact value with the expected revision. Treat the version as opaque.
2. Generate a new GUID in 32-digit N format for a new user action. Send it as `X-Operation-Id` with the original `X-Operation-Version` on PATCH, POST verifications or POST cancel. Missing or malformed headers return 400. Never refresh the version of a delayed action.
3. After an uncertain response, POST to `/api/v1/prescriptions/{requestId}/reconcile` with the same headers and `{"expectedRevision":2,"action":"inspect"}` using the original revision. This reads the attempt without resubmitting the decision. A resolved attempt returns `operationStatus` of `committed` or `aborted`. Reload status after resolution.
4. A 409 `savePending` or 503 `outcomeUnknown` blocks normal retry, cancellation and handover. Only for explicit recovery, use the same reconciliation request with `"action":"fence"`. If the row is locked, wait and inspect again. A fence preserves a committed result. Otherwise it can abort that pending reservation or invalidate the original version before a delayed admission. Never infer rollback from elapsed time or an unchanged GET.
5. Revalidate manually before starting another action with a fresh ID and version. A slot retains only the latest outcome. Escalate unknown older attempts with the request and correlation references. Never send identity answers or document data to reconciliation.

The API reserves under the current Counter assignment, then locks and checks the session, grants and request again for completion. Only the matching operation can pass its pending check. The business change, final slot and mandatory audit share the completion transaction. Customer lookup clearance still commits separately. No automatic retry, automatic fence or additional schema change is involved.

## KAN-51 · Counter customer verification

Use the active Counter session over HTTPS with X-Context-Version. Both writes require the session CSRF proof and trusted Origin. The server derives the store and assignment. Use synthetic data only.

- POST /api/v1/prescriptions with customerId, name and birthDate (yyyy-MM-dd). Only an active, exact ID and date match with the full name creates a draft (201 and Location). Compare names using NFC, collapsed whitespace and ordinal case-insensitive comparison. Keep accents, punctuation and word order.
- GET /api/v1/customers/{customerId} with X-Request-Id returns the profile only while the session, assignment, context, request revision, passing verification and identity version are current.
- POST /api/v1/prescriptions/{requestId}/verifications with type customerMatch, expectedRevision, name and birthDate rechecks the assigned draft without opening another. After a line edit, a successful recheck restores the current product check requirement.

An authorised lookup clears the prior binding in a separate commit. Only the latest generation may bind. Unknown, inactive and mismatched registrations return 403 matchFailed. CustomerVerification:AttemptsPerMinute defaults to five admissions per staff ID in a rolling 60 seconds across both writes. The sixth returns 429 with Retry-After. The window survives sign-in and workspace changes within one process. Use shared state before scaling out.

Keep request bodies and identity answers out of logs. If audit persistence fails, withhold data and reconcile uncertain commits by reference before retrying. If clearance fails, the API expires the browser cookie and attempts server-side revocation. Check revocation after a storage outage.

## KAN-59 · Medication history

After a Counter match, call `GET /api/v1/customers/{customerId}/medication-history` over HTTPS with the protected cookie, `X-Context-Version` and the current `X-Request-Id`. The profile route still supplies age. A store switch requires another match. A successful history read requires a committed audit event.

The response contains reviewedAt (UTC or null), status and entries. Rows mean recorded, an empty reviewed set means reviewedEmpty and an empty unreviewed set means unknown. All entries for this customer are returned across stores. A prior reference is a prior ID. A completed reference is an item ID with the captured medicine name and the supply date in the original store. Sort by date descending, null last, then source and reference in ordinal order. No paging or additional grants are required.

## KAN-55 · Store stock reads

[KAN-99](https://enterprisesystems-2026.atlassian.net/browse/KAN-99) separates the stock read path across four projects.

- [Domain](src/PrescriptionManagement.Domain/Stock/StockPolicy.cs) calculates the store business date, batch eligibility, balances, availability and low-stock flag.
- [Application](src/PrescriptionManagement.Application/Stock/GetStockAvailability.cs) reads one authorised store and medicine through `IStockReader` and builds the summary and ordered batch views.
- [Infrastructure](src/PrescriptionManagement.Infrastructure/Persistence/EfStockReader.cs) reads batches in expiry and batch ID order. The reader shares a scoped context with `GrantSelectionStore`, which holds session and grant locks through the query and audit.
- [Api](src/PrescriptionManagement.Api/Stock) maps routes and failures. It releases the response only after commit.

Send the staff session cookie and current `X-Context-Version` with either GET. Supply exactly one medicine ID. No customer encounter is required.

- `/api/v1/stores/A/availability?medicineId=M101` returns the catalogue flag, store date, usable units, availability and warning for any role authorised at A.
- `/api/v1/stores/A/inventory?medicineId=M101` adds physical units and lots ordered by expiry then batch ID. Inventory and Manager require store scope. Administrator may request one existing store at a time. Counter receives 403.

Expiry day counts in the store time zone. Fewer than ten usable units triggers a warning. Availability, inventory summary and receipt lines use the same text, for example `Store A · M101 · 9 usable units remaining`. At ten or more, `lowStock` is false and `warningText` is null. Render the receipt warning immediately after confirmation. A fresh lookup replaces the live warning for the selected store and medicine. A receipt retry keeps the original warning and quantity. A known product with no local batches returns outOfStock. Positive physical stock with no usable units returns expiredOnly. Unknown medicines return 404 after scope checks. These reads never reserve or deduct stock.
