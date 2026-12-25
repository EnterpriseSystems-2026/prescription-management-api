---
name: verify-prescription-story
description: Map a COMP70047 prescription story to its business rules, design acceptance tests or review actual API, MySQL and Playwright evidence for that story.
---

# Verify a prescription story

Resolve the US number in [the sprint plan](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/dev/02-system-analysis/System-Analysis-and-Sprint-Plan.md) and the R numbers in [the assignment guide](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/dev/01-project-management/COMP70047-Assignment-Guide.md). Distinguish older case assumptions from agreed behaviour. If a rule is open, state the assumption and identify which assertion would change.

Use the [test matrix](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/dev/04-testing/Testing-Strategy.md) to select the smallest checks that prove the story. Record the fictional fixture, action, expected response or screen, and persisted outcome. Include the relevant refusal or boundary case.

For stock changes, compare both stores before and after. Distinguish retrying one request from racing two different requests. Check completed records and balances together. A disabled button alone cannot prove the API enforces a rule.

For planning, return proposed checks. For execution, use the available test projects and an isolated test database. If a component is missing, report which checks remain unrun. Never substitute a mock result for a real database or browser run.

Summarise by story and requirement with expected outcome, actual outcome, pass/fail/unrun, evidence location and remaining decisions. Include a reproducible command for each executed suite.
