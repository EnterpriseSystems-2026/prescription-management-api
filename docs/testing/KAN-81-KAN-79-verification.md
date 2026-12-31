# KAN-81 and KAN-79 · Prescription reporting

[US07 / KAN-10](https://enterprisesystems-2026.atlassian.net/browse/KAN-10) · R04 · [Database](https://enterprisesystems-2026.atlassian.net/browse/KAN-81) · [API](https://enterprisesystems-2026.atlassian.net/browse/KAN-79) · base `137cfcc`

## Reproduce

Follow the [ordered checks](../../README.md#disposable-persistence-and-http-checks) on fresh disposable MySQL 8.4. Run the first command in step 10 before MedicationPersistenceRoundTrip and the second in step 17 after AtomicSupplyRoundTrip. Keep all intervening checks and cleanup.

```powershell
dotnet test -c Release --no-build --filter FullyQualifiedName~ReportHttpRoundTrip
dotnet test -c Release --no-build --filter FullyQualifiedName~ConfirmationHttpRoundTrip
```

## Independent fixture

[ReportHttpRoundTrip](../../tests/PrescriptionManagement.Api.Tests/ReportApiTests.cs) freezes the session clock on 17 January 2027. Both stores start in Europe/London. P01 is A, C001, M101, one unit at midnight on 15 January. P02 is A, C002, M102, two units at 23:59. P03 is B, C001, M102, three units at the next midnight. A refused request and a rolled-back completion must contribute nothing. The fixture is removed before seeding medication history.

| GET /api/v1/reports/prescriptions | References newest first | Prescriptions | Units |
| --- | --- | ---: | ---: |
| No filters | P03, P02, P01 | 3 | 6 |
| from=2027-01-15&to=2027-01-15 | P02, P01 | 2 | 3 |
| customerId=C001 | P03, P01 | 2 | 4 |
| medicineId=M102 | P03, P02 | 2 | 5 |
| 15 January and C001 and M101 | P01 | 1 | 1 |
| 15 January and C001 and M102 | Empty | 0 | 0 |

- **AC1** Verify the six sets, the selected filters and full totals on a one-row page and a page beyond the end. Changing only B's zone to America/New_York moves P03 into the 15 January result. Restore B afterward.
- **AC2** Empty matches return 200. Reversed dates return 422 and invalid dates or duplicate selections return 400. Errors withhold rows and totals.
- **AC3** Selecting A alone returns two receipts and three units. Explicit B and mixed A+B are denied under that selection. Selecting both grants and using an organisation grant each return three receipts and six units. Check anonymous, Counter, Inventory, stale version, ended grant and audit outage cases. Verify six fields per row and no live session after logout.

## Live reconciliation and storage

[ConfirmationHttpRoundTrip](../../tests/PrescriptionManagement.Api.Tests/ConfirmationApiTests.cs) runs independently of P01–P03. Query A as manager for C001 and M101 on 15 January. The split supply uses two batches and appears once for five units. A later sale contributes one unit. The recovered HTTP confirmation contributes one unit with the original reference and UTC time. Expect three rows and seven units despite replay and interrupted attempts.

The [application](../../src/PrescriptionManagement.Application/Sessions/PrescriptionReport.cs) resolves the selected grants and converts each local date to a UTC interval ending at the next local midnight. The [reader](../../src/PrescriptionManagement.Infrastructure/Persistence/EfReportReader.cs) joins permitted stores through the opening assignment and requires a matching confirmation. The completion primary key and unique request line guarantee one row per receipt. No batch, customer profile or clinical joins are needed. A single statement reads totals and the page from one snapshot, ordered by completion time then reference. Later page requests can reflect new sales.

The existing assignment, request, completion and line indexes support this path. The runtime already has SELECT on these tables. No migration or permission expansion. The session transaction commits the report audit before release. Browser filter presentation, clearing stale results, independent acceptance and a separate database repository handoff remain outside this API check.

## Verified 31 December 2026

All six fixture sets and totals, scope denials, local day boundaries, audit failure and the separate live reconciliation passed. Locked restore, Release build with warnings as errors, EF model drift check and 30 fast tests passed. Each of two fresh disposable MySQL 8.4.13 instances over TLS VerifyCA passed all 22 ordered checks. That gives 52 distinct tests and 44 integration executions. The report check and additional confirmation assertions are permanent. No checks were disabled.

Each instance finished with six movements, zero live sessions and zero bound encounters. Verified removal of schemas, temporary users and instance directories.
