# KAN-69 · Atomic supply persistence

[Database task](https://enterprisesystems-2026.atlassian.net/browse/KAN-69) · [US05 / R01 and R03](https://enterprisesystems-2026.atlassian.net/browse/KAN-8) · [Reproduction and grants](../../README.md#disposable-persistence-and-http-checks) · [Persistence tests](../../tests/PrescriptionManagement.Api.Tests/SupplyPersistenceTests.cs)

## Transaction boundary

The authorised Counter caller owns the READ COMMITTED transaction. After staff, session and grant checks, SupplyStore locks the request and line, checks current customer evidence and the live product rule, then locks batches for the opening store and medicine. It calculates one store-local date after acquiring the locks. The domain allocates positive eligible units by earliest expiry and then batch ID. Shortage leaves every batch intact.

One save records deductions, one movement per allocated batch, frozen line values, completion, request state, encounter clearance and a mandatory audit event. Only the outer commit makes the result final. A retry checks active authority, the stored revision and reconciled movements before returning the original receipt. A partial KAN-61 fixture cannot be used as a valid receipt.

## Disposable verification

30 December 2026 · Based on dev at `a43a62a`. Locked restore, warning-free Release build and EF model check passed. Both SQL directions reviewed. All 30 non-database tests passed. Each of two fresh MySQL 8.4.13 instances passed 18 ordered integration tests (36 executions, 48 distinct tests overall). TLS VerifyCA on loopback ports 34691 and 34692. The initial provisioning script omitted operation column grants and a separate checksum query failed. Corrected the grants and used the fixture assertions in SupplyUpgrade for the populated comparison. Final runs used the Release test assembly with the [README filters](../../README.md#disposable-persistence-and-http-checks). No temporary source edits. Both sets of accounts, schemas and instance data were removed.

| Check | Result |
| --- | --- |
| Migration 8 | Empty apply, repeat, rollback and populated upgrade passed. The new ledger started empty. A nonempty ledger blocked downgrade. |
| Split allocation | Five M101 units at A used four from A1 and one from A2. Five usable units remained. The expired batch stayed at five and B retained 24. One completion joined to one history line. |
| Retry | A later sale left four usable units. After a catalogue rename, retry returned the original name, balance of five, reference and timestamp without another deduction or supply event. The supplied line rejected a direct edit. |
| Refusals and failure | Missing product evidence, a different store and eleven requested units produced no supply. An invalid audit actor and a separate rollback after flushing the transaction left no movements, snapshot, completion or committed deduction. |
| Last unit | Two Counter assignments targeted one M103 unit expiring on the business date. The competing connection timed out while the winner held the batch. After commit the competing request saw shortage. One movement and one completion survived. |
| Reconciliation | Each schema ended with three additional completions, four movements, three supply events, zero live sessions and zero bound encounters. Runtime completion edits and movement deletion were denied. |

## Handoff

The API confirmation handler, error responses, network interruption recovery and integrated AC6–8 checks belong to KAN-67 and KAN-70. The history assertion checks the completed line join. Reopening the customer history screen remains an integrated check. No shared schema, deployed grants or frontend changed.
