# KAN-77 and KAN-75 · Usable stock and receipt warnings

[US06 / KAN-9](https://enterprisesystems-2026.atlassian.net/browse/KAN-9) · R06 · [Persistence](https://enterprisesystems-2026.atlassian.net/browse/KAN-77) · [API](https://enterprisesystems-2026.atlassian.net/browse/KAN-75) · base `f7c2f87`

## Reproduce

Follow the [ordered disposable checks](../../README.md#disposable-persistence-and-http-checks) on fresh MySQL 8.4. Step 17 runs the extended [ConfirmationHttpRoundTrip](../../tests/PrescriptionManagement.Api.Tests/ConfirmationApiTests.cs) once after AtomicSupplyRoundTrip. Continue through the audit checks and cleanup.

```powershell
dotnet test -c Release --no-build --filter FullyQualifiedName~ConfirmationHttpRoundTrip
```

## Reconciliation

The synthetic Counter session uses 15 January 2027. The fixture observer independently sums persisted batches by store and medicine, including expiry day. A0 holds five expired M101 units. A2 starts this check with four eligible units and A67 adds six. The application reads availability through the authorised store endpoint. Only the fixture writer adds, adjusts and removes A77.

| Action | Store and product | Physical | Usable | Expected API result |
| --- | --- | ---: | ---: | --- |
| Before confirmation | A M101 | 15 | 10 | Clear |
| Confirm one from A2 | A M101 | 14 | 9 | Receipt and lookup warn |
| Add one expiring today in A77 | A M101 | 15 | 10 | Lookup clears, retry retains nine |
| Increase A77 to two | A M101 | 16 | 11 | Clear |
| Remove A77 | A M101 | 14 | 9 | Warn again |
| Supply the final unit to one of two competing requests | A M103 | 0 | 0 | Winning receipt and lookup warn |
| Switch to B | B M101 | 24 | 24 | Clear, A receipt inaccessible |

For AC1–AC3 the warning includes store, medicine and usable quantity, for example `Store A · M101 · 9 usable units remaining`. Clear responses return false and null. [StockPolicy](../../src/PrescriptionManagement.Domain/Stock/StockPolicy.cs) owns the threshold. The [shared formatter](../../src/PrescriptionManagement.Application/Stock/StockModels.cs) takes the live usable sum for availability and inventory, or the committed line balance for confirmation and recovery.

The [batch and movement mappings](../../src/PrescriptionManagement.Infrastructure/Persistence/StockBatch.cs) and [receipt mappings](../../src/PrescriptionManagement.Infrastructure/Persistence/MedicationMappings.cs) suffice. The test checks one A2 movement for the M101 item, its saved usable_after of nine, the completion reference and identical receipt JSON after replenishment. Replay leaves completion and movement counts unchanged. No mutable warning flag, migration or new database rights are needed.

The API supplies the immediate warning and later clear state. Browser rendering, store-switch display and colour-independent readability require frontend acceptance. Database repository fixture guidance remains a separate handoff.

## Verified 31 December 2026

All table rows passed on two fresh disposable MySQL 8.4.13 instances over TLS VerifyCA. Locked restore, Release build with warnings as errors, EF model drift check and 30 fast tests passed. All 21 ordered checks passed once per instance, giving 51 distinct tests and 42 integration executions. The existing confirmation test was extended permanently. No checks were disabled.

Both runs returned the original receipt after replenishment, with no duplicate movement or completion. Each finished with six movements, zero live sessions and zero bound encounters. Verified removal of schemas, temporary accounts and instance directories.
