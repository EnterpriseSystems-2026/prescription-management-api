# COMP70047 testing strategy

**Proposed automation.** Start with C# unit and API integration tests in this repository. Add Playwright Test with TypeScript in the dedicated `prescription-management-e2e` repository when the first working screen is available. The browser suite can exercise either PHP or Next.js through the real API. Confirm suite ownership with the frontend developer.

## What each test should prove

Use fast unit tests for calculations and decisions. Use the API with a disposable MySQL 8.4 database for persistence, constraints and transactions. Use Playwright for workflows that a staff member can observe. Each row is a planned check. Repeat US04 with the confirmation endpoint in Sprint 2.

| Sprint and story | Requirement | Playwright journey | Backend evidence |
|---|---|---|---|
| 1 · US01 | R01 | Find C001, then try an unknown ID. The previous record clears and the request cannot proceed. | Reject unregistered customers without a stock change. |
| 1 · US02 | R02 | Select two customers with the same name. Only the selected customer's history appears. | Check age on either side of a birthday with a fixed date. Verify history ownership. |
| 1 · US03 | R03 | Switch stores and compare batches, expiry dates and quantities. | Query the same medicine in two stores. Verify batch isolation. |
| 1 · US04 | R05 | Compare flagged and ordinary medicines. Fail the ID check and verify no success screen appears. | Submit directly without the required verification. Assert no deduction or completed record. |
| 2 · US05 | R01, R03 | Pass the check and confirm one unit. Refresh the receipt and verify a single completion. | Retry the same request, race two requests for one unit and force a failed write. Verify balances and transaction counts. |
| 2 · US06 | R06 | Confirm a change from 10 to 9 in A. Check the warning appears only in A. | Test 11, 10, 9 and 0 against the agreed stock definition. |
| 2 · US07 | R04 | Filter by date, customer and medicine, then clear filters and try an empty result. | Compare returned IDs to known completed records, including date boundaries and failed requests. |

## First end-to-end demonstration

Seed a registered C001 and flagged M101 with 10 usable units in A and 24 in B. In store A, request one unit, pass the staff ID check and confirm. Expect a receipt and a warning at 9. Reload and confirm B still has 24. Once reporting is available, find exactly one completed record for that request. Run the refusal case separately with fresh data.

## Running the suite once implemented

- Chamara maintains API tests and deterministic seed data. Propose that the frontend developer maintains browser tests and the project lead reviews results against Jira acceptance criteria.
- In GitHub Actions, build the API, apply migrations to an empty test database and run backend tests. Start browser checks against a compatible API and UI after both are ready. Record both revisions for cross-repository failures.
- Begin with Chromium on pull requests. Use accessible role and label locators, retrying assertions and isolated fixtures per worker. Avoid fixed sleeps and shared mutable stock. Keep fixture setup outside deployed public endpoints.
- Save a sanitised report and failure trace with restricted access. Exclude secrets, authentication state and real customer information. Link the run and actual outcome to the story. Record skipped and unrun cases explicitly.
