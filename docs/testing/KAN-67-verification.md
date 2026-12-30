# KAN-67 · Confirmation and receipt recovery

[US05 / KAN-8](https://enterprisesystems-2026.atlassian.net/browse/KAN-8) · [KAN-67](https://enterprisesystems-2026.atlassian.net/browse/KAN-67) · [KAN-69 handoff](KAN-69-verification.md) · [HTTP tests](../../tests/PrescriptionManagement.Api.Tests/ConfirmationApiTests.cs) · [Contract](../../README.md#kan-67--confirm-supply-and-recover-a-receipt)

30 December 2026 · Base `7397947`. Locked restore, warning-free Release build and EF drift check passed. 30 fast tests plus 19 ordered integration tests on each of two disposable MySQL 8.4.13 instances passed (49 distinct cases, 38 database executions). TLS VerifyCA on loopback ports 34761 and 34762. Six movements, zero live sessions and zero bound encounters remained per schema. Both schemas, accounts and instance data were removed. No temporary source changes.

The Counter client supplies only the expected revision in the body. The API requires the existing operation headers for delayed-write protection. The authorised request lock serialises confirmation with edits and cancellation. A matching pending attempt can execute its own supply. Recovery has a read-only guard and validates authority and allocation before returning the frozen receipt.

| Criteria | Disposable HTTP evidence |
| --- | --- |
| AC1, AC3 | C001 received one M101 from A. Usable units went from 10 to 9 and B retained 24. The client discarded the first response. POST retry and GET returned the same receipt and one supply event remained. Manager and other-store access were refused. |
| AC2 | Line selection rejected zero, negative, fractional and excess quantities and an unknown product. Confirmation rejected extra line fields and a nonpositive revision. |
| AC4 | Two Counter assignments raced for one M103 unit on its expiry day. One confirmation succeeded and one returned 409 insufficientStock. The lot ended at zero with one movement. |
| AC5 | A disposable AFTER UPDATE trigger interrupted deduction. A separate audit outage failed the outer transaction after the supply save. No partial balances, completion, movement or snapshot survived. Explicit fencing allowed a fresh attempt. |
| AC6, AC8 | Direct confirmation was refused after failed matching, inactive registration, an unanswered check, failure, unavailable evidence and an edit invalidating a pass. |
| AC7 | The history endpoint returned the new item reference once after an authorised rematch. Refused branches added no completion. |

Use the [ordered README filters](../../README.md#disposable-persistence-and-http-checks). The HTTP suite uses ASP.NET Core TestServer and the restricted runtime connection. Only the disposable fixture writer creates and drops the interruption trigger. Discarding a response exercises recovery without simulating a physical network failure. Frontend and KAN-70 acceptance remain separate.
