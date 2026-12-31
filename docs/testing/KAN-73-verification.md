# KAN-73 · Audit ordering and restricted access

[US14 / KAN-42](https://enterprisesystems-2026.atlassian.net/browse/KAN-42) · N01, N05 · [Database criteria](https://enterprisesystems-2026.atlassian.net/browse/KAN-73)

## Reproduce

Follow the [ordered disposable checks](../../README.md#disposable-persistence-and-http-checks) through confirmation on each fresh MySQL 8.4 schema. With the same grants run the following once, then complete README cleanup.

```powershell
dotnet test -c Release --no-build --filter FullyQualifiedName~AuditOrderingRoundTrip
```

[AuditPersistenceTests](../../tests/PrescriptionManagement.Api.Tests/AuditPersistenceTests.cs) uses the existing [mapping](../../src/PrescriptionManagement.Infrastructure/Persistence/PrescriptionContext.cs) and [first migration](../../src/PrescriptionManagement.Infrastructure/Migrations/20261228081102_SessionPersistence.cs). The indexes on `(at_utc, event_id)` and `(action, at_utc, event_id)` cover both orderings. The timestamp has microsecond precision and the ID and action use binary collation. No migration or grant change is needed.

## Fixture and reconciliation

The runtime login inserts synthetic events. The disposable migration login observes fresh, untracked pages of two rows for 1 January 2030 UTC. E739 falls at midnight, E732–E735 one microsecond later, E731 two microseconds later. E730 falls at the exclusive upper bound. Only E734 has action `signIn`.

After both first pages, the runtime login appends E736 at one second past midnight. Continue in descending time and ID order using the previous page’s last row. Accept an earlier time or an equal time with a smaller ID.

| Action | First page | Second page | Third page | Next | Fresh first page |
| --- | --- | --- | --- | --- | --- |
| All | E731, E735 | E734, E733 | E732, E739 | Empty | E736, E731 |
| auditReview | E731, E735 | E733, E732 | E739 | Empty | E736, E731 |

Exact sequence equality detects omissions and duplicates. The append sorts ahead of the cursor. This check makes no snapshot guarantee for backdated inserts. The runtime login attempts to read, change and delete E735. Each must fail with MySQL 1142 and the observer must still find the original reason.

## Scope

This is database evidence only. KAN-71 owns protected reads and review recording. No endpoint, UI or role acceptance was exercised for audit review. Fixture guidance stays here pending a separate database repository handoff.

## Verified 31 December 2026

Base `82de5fb`. Locked restore, Release build with warnings as errors and EF model drift check passed. The [README commands](../../README.md) passed 30 fast tests once and 20 ordered integration tests on each of two disposable MySQL 8.4.13 instances (TLS VerifyCA, loopback ports 35731 and 35732). That gives 50 distinct tests and 40 database executions in the completed runs.

Both instances returned every ID in the table in order. Both rejected all three runtime operations with 1142 and retained E735 unchanged. Each finished with six stock movements, zero live sessions and zero bound encounters. Verified removal of both schemas, temporary users and instance directories.

An earlier provisioning check counted revoked sessions as live. The local runner was corrected to count only unrevoked sessions and the sequence restarted on fresh targets. No existing tests were modified.
