# KAN-94 · Disposable worker profiles

[Story](https://enterprisesystems-2026.atlassian.net/browse/KAN-94) · [Loader](../../tools/PrescriptionManagement.Fixtures/Program.cs) · base `686ffea` · local MySQL 8.4 only

## Inputs and boundaries

Use the [canonical v1 guide](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/main/05-development-readiness/Synthetic-test-data.md). Set `$Data` to the local folder holding [fictional-cases.json](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/main/05-development-readiness/data/fictional-cases.json) and, for lookup, [lookup-1000.csv](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/main/05-development-readiness/data/lookup-1000.csv). [Profile.cs](../../tools/PrescriptionManagement.Fixtures/Profile.cs) pins SHA-256 over UTF-8 text with LF endings. Review mapping and checksum changes together. The tool requires migration `20261230081332_SupplyMovements` and checks the applied sequence.

| Profile | Baseline | Isolation |
| --- | --- | --- |
| counter | 11 staff, grants, four customers, reviews, two prior entries, five medicines, eight lots | A/M101 physical 15, usable 10. B/M101 usable 24. No requests or receipts. R101 and P101 are walkthrough labels only. |
| access | All staff and grants, C001 and M101 stock at both stores | No prior history, transactions or audit evidence. S008 disabled, S010 unassigned, S006 manager at A and B. |
| reporting | S003, S006, S009 and disabled S001/S004 as historical actors. Four requests, three receipts, six units | P04 refused. Three dedicated depleted lots, three movements, verification and supply evidence. No opening stock. All six canonical filter sets checked. |
| lookup | Store A, S001 and G1, L0001–L1000 from the pinned CSV | No C001–C004, inventory, history or receipts. |

The clock argument is a UTC instant with whole seconds. Use `2027-01-15T09:12:43Z` or `2027-01-17T09:12:43Z` for reporting. A different day shifts grant starts, expiry, prior history and reporting dates together. Birth dates remain fixed. Reviewed records use the supplied instant. The emitted clock sets the data baseline. Supply the same instant through the test host's TimeProvider for frozen-time scenarios. The loader does not change the API or system clock.

## Provision and reproduce

Use a dedicated local disposable server with TLS, its own generated CA and an independently verified server UUID. The server hostname must match the worker machine. No tunnels, shared instances or hosted targets. A trusted provisioner creates accounts only. Never pass server administrator credentials to the tool.

Set these process-only variables with the `PMS_FIXTURE_` prefix.

| Suffix | Required value |
| --- | --- |
| ENV | `local-disposable` |
| UUID, PORT, CA | Expected server UUID, dedicated TCP port 1024–65535 and trusted CA file. Host fixed to 127.0.0.1. |
| RUN, WORKER | Fresh 16 lowercase hex digits per run and unique 1–6 lowercase letters or digits per worker |
| OWNER, PASSWORD | Independent random 32 lowercase hex ownership marker and random migration account password for that worker |
| STAFF_PASSWORD | Separate disposable staff password of at least 16 characters for create. Usernames are staff IDs. Only Identity hashes are stored. |

For each worker derive the database name as `pmsfx<run><worker>` and append `m` for its MySQL account. Verify the database and account names are unused. Provision that account at 127.0.0.1 with REQUIRE SSL, a JSON account attribute named `marker` equal to OWNER and only SELECT, INSERT, UPDATE, DELETE, CREATE, ALTER, INDEX, REFERENCES, TRIGGER and DROP on that exact database. Leave the database absent. Use a separate least-privilege runtime identity for API tests. Never use the loader account to serve requests. Review trigger and binary logging prerequisites in the [README](../../README.md#kan-69--atomic-supply-persistence).

Run the [worker commands](../../README.md#local-synthetic-profiles). Stop on a nonzero exit. Create checks the input and identity, issues CREATE DATABASE without reuse, records ownership in a fixture-only table, migrates and loads the profile transactionally after DDL. Verify checks baseline invariants before scenario writes. Retire rechecks the server, authenticated account, selected database and marker before dropping that exact database. It can also retire an interrupted migration with an intact ownership record. If ownership cannot be verified, stop and reconcile with the original provisioner. Never retry against another target. The provisioner must revoke temporary identities, verify absence and dispose of the instance. No runtime grant changes or deployed reset endpoint.

### Five-worker rehearsal

After the [Release build](../../README.md#run-locally), use a dedicated PowerShell process. Set ENV, UUID, PORT, CA and RUN as above. Prepare `$Workers` as a hashtable keyed by a through e, each value holding that account's Owner and Password. The [check script](../../tools/PrescriptionManagement.Fixtures/Test-Profiles.ps1) generates the disposable staff password.

```powershell
& ./tools/PrescriptionManagement.Fixtures/Test-Profiles.ps1 -Data $Data -Workers $Workers
```

Keep counter a and reporting b live together. Reject reuse, invalid clock and profile, reset, wrong marker, wrong UUID, hosted mode and repeated retirement. Verify b again after removing a. Recreate the counter baseline on c, load access on d with the previous day's clock and lookup on e. Verify and retire each. Run the existing [ordered regression suite](../../README.md#disposable-persistence-and-http-checks) on separate fresh targets.

## Verified 31 December 2026

The final five-worker rehearsal passed on a fresh local MySQL 8.4.13 instance with TLS VerifyCA. All four profiles passed their baseline checks, including the six report cases, 1,000 lookup customers and repeated counter creation. A and B coexisted without mixing. Removing a left b verifiable. All eight negative checks failed closed. Verified removal of all five databases and temporary accounts and the instance directory.

An initial migration attempt failed because EF lacked a named connection. Its entire disposable instance was removed. The loader now opens the named target and verifies identity and ownership again on the EF connection. A preliminary rehearsal passed before additional baseline assertions were added.

Locked restore, Release build with warnings as errors, EF no drift and 30 fast tests passed. On two separate MySQL 8.4.13 instances all 22 ordered regression checks passed per instance, with verified cleanup. These 52 distinct regression tests are separate from the loader rehearsal. The API and its existing tests were unchanged.

No Azure resources were accessed or deployed. The hosted lifecycle requires separate authorisation and remains unverified. Browser automation, a deployed reset route and changes to the database repository are outside this local implementation.
