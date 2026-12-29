# KAN-97 regression baseline

[Task](https://enterprisesystems-2026.atlassian.net/browse/KAN-97) · 29 December 2026 · `dev` at `15857b89bb574992b36be0e0c0ae8c6491d7c142` · Windows, .NET SDK 10.0.405, EF Core 10.0.16, MySQL 8.4.13.

**All 35 distinct cases passed across the two test phases.** The 11 integration cases passed on each of two disposable schemas (22 executions). Both schemas and all four temporary accounts were verified removed. The isolated server was shut down.

## Reproduce the checks

Run from the repository root with no `PMS_TEST_*` variables set.

```powershell
dotnet tool restore
dotnet restore --locked-mode
dotnet build -c Release --no-restore -warnaserror
dotnet test -c Release --no-build --list-tests
dotnet test -c Release --no-build
dotnet tool run dotnet-ef migrations has-pending-model-changes -p src/PrescriptionManagement.Api --configuration Release --no-build
dotnet tool run dotnet-ef migrations script -p src/PrescriptionManagement.Api --configuration Release --no-build
```

Locked restore and build passed with zero warnings or errors. Discovery found 35 cases. The first run passed 24, failed 0 and skipped the 11 disposable MySQL cases as expected. EF reported no pending changes. The forward script creates 19 application tables plus migration history.

## Disposable integration checks

The existing listener failed CA verification before provisioning. A separate loopback MySQL instance used its own data directory, CA and temporary accounts. In a temporary export of the baseline commit, only `SessionPersistenceTests.Open` changed from port 3306 to 34397. Locked restore and Release build passed there too. No repository source changes or development database access were needed.

Follow the [README provisioning, grants and cleanup steps](../../README.md#disposable-persistence-and-http-checks) on two fresh synthetic schemas. For the alternate port, use the same port in the temporary test copy, provisioning client and listener check. Verify server UUID, account ownership and TLS. Run each filter once per schema in the order below, applying the README grant changes between filters. A exercises empty rollback and reapply. B exercises forward migration without DROP.

```powershell
dotnet test -c Release --no-build --filter "FullyQualifiedName~$filter" --logger "console;verbosity=detailed"
```

| Filter in execution order | A | B | Evidence checked on each |
| --- | --- | --- | --- |
| ApplyToEmptySchemaTwice | Pass | Pass | Empty to five migrations, repeat application, 20 tables |
| VerifyRuntimeMappings | Pass | Pass | Two retained audit events, zero sessions, audit reads and mutations denied |
| SessionHttpRoundTrip | Pass | Pass | Login, expiry, replacement, logout and audit failure, zero live sessions |
| GrantIntegrityRoundTrip | Pass | Pass | Concurrent grants and session writes, four committed workspace changes |
| WorkspaceHttpRoundTrip | Pass | Pass | Ten further changes, 14 cumulative, zero live sessions |
| CustomerPersistenceRoundTrip | Pass | Pass | Four customers, one request and verification, no encounters |
| CustomerHttpRoundTrip | Pass | Pass | Match, recheck and refusals, no live sessions or bound encounters |
| MedicationPersistenceRoundTrip | Pass | Pass | Two prior records, six lines, three completions, 12 runtime write denials |
| HistoryHttpRoundTrip | Pass | Pass | Ordering, access and audit failures, no live sessions or bound encounters |
| StockBatchRoundTrip | Pass | Pass | Eight batches, five medicines, three runtime write denials and referenced medicine deletion blocked |
| StockHttpRoundTrip | Pass | Pass | Four roles, eight batches after temporary loads, no live sessions or bound encounters |

On the fixture date of 15 January 2027, M101 had 15 physical and 10 usable units at A, 24 physical and 24 usable at B. Both runs verified the original M101 inventory response while loading M103.

### Local performance observations

Each fixture size used 20 timed in-process reads. Values are p95 milliseconds in ascending size order. These observations reflect local load and are unsuitable as release thresholds.

| Probe | Row counts | Schema A | Schema B | Readers per request |
| --- | --- | --- | --- | --- |
| PT59 history | 0, 2, 10, 50, 100, 500, 1000 | 185.2, 117.4, 166.5, 112.9, 125.0, 140.6, 99.8 | 112.1, 128.5, 117.5, 149.5, 115.5, 118.0, 182.8 | 15 |
| PT55 inventory | 1, 10, 100, 1000 | 111.6, 105.0, 152.2, 112.9 | 404.6, 124.1, 114.0, 123.1 | 11 |

## HTTP behaviour to preserve

Representative assertions from the [test suite](../../tests/PrescriptionManagement.Api.Tests). Paths below use `/api/v1` except readiness. Refusals are grouped by flow.

| Flow and role | Success | Refusal examples |
| --- | --- | --- |
| Public GET `/health/ready` | 200, only `status=ready`, no cookie or caching | POST 405, missing route 404, Problem Details |
| Staff GET `/session/csrf`, POST and GET `/session`, POST `/session/logout` | Token, authenticated session, logout 204 | 401 unauthenticated, 403 accessDenied, 429 rateLimited, 503 auditUnavailable |
| Staff PUT `/session/workspace` | 200 for valid grant selection | 422 invalidInput, 409 staleContext, 503 auditUnavailable |
| Counter POST `/prescriptions` and `/prescriptions/{requestId}/verifications` | 201 draft after match, successful recheck | 403 matchFailed, 409 staleRevision, 429 rateLimited |
| Counter GET `/customers/{customerId}` and `/customers/{customerId}/medication-history` | Bound profile and ordered history | 403 accessDenied, 404 notFound, 503 auditUnavailable |
| GET `/stores/{storeId}/availability` and `/inventory` | 200 summary for all four roles, batches for Inventory, Manager and Administrator within scope | Counter inventory or out-of-scope store 403, unknown medicine 404, stale context 409 |

## Gaps for the next review

- PT55 at one row varied from 111.6 to 404.6 ms. Repeat under controlled load before attributing timing changes to a refactor. The suites check reader counts and results without enforcing a latency limit.

- The [generated OpenAPI snapshot](KAN-97-openapi.json) has 12 operations across 11 paths. It lists 200 for logout while HTTP tests require 204. It omits refusal responses. Preserve tested behaviour and resolve contract discrepancies separately.
- The current OpenAPI test checks only readiness and login metadata. The snapshot was captured by saving the raw Development document in an isolated copy of that test. Compare future documents manually until automated comparison exists.
- HTTP checks use an in-process host. Workspace probes include test-only routes. Browser, live Kestrel, deployment and frontend acceptance remain outside this baseline.
- The MySQL run covers the alternate port. The existing listener's certificate issue remains unresolved. Recheck its trust configuration before using the default port.
