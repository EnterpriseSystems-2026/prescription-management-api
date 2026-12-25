# COMP70047 | System analysis and sprint plan

**Planning draft** · [Assignment guide and assessment evidence](COMP70047-Assignment-Guide.md) · Both submissions due **10 February 2027**

## 1. What should the team build?

Build a small web application for staff at two fictional Drugs 4U stores. A staff member should be able to find a registered customer, check a medicine request, confirm it once and see the correct stock and prescription history afterwards. A manager should be able to explain a change in stock by finding the corresponding transaction.

The working case describes paper records. The risks below are hypotheses to validate with the team. The acceptance tests show how to evaluate the proposed improvement without claiming measured benefits before testing.

| Question staff need to answer | Risk in the current process | Proposed behaviour | Evidence |
| --- | --- | --- | --- |
| Am I looking at the right customer? | A name alone may identify several people. | Search by customer ID and show registration and relevant history. | Two customers share a name. Only the selected ID's history appears. |
| Does this item require an ID check? | Staff could overlook a product rule. | The API identifies flagged products. The screen prompts staff and the API enforces the decision. | Call confirmation directly while a check is outstanding. Stock stays unchanged. |
| Can this store supply the request? | A combined balance could include another store's stock or expired batches. | Show quantities by store and batch. Recheck eligibility at confirmation. | A lacks usable units while B has plenty. A cannot fulfil the request. |
| Did the transaction complete? | A retry or a second counter could cause a duplicate deduction. | Save completion and stock changes together. Make confirmation safe to retry. | Repeat the confirmation and race two requests for the last unit. |
| Can I reconstruct the day's activity? | Paper totals may disagree with stock. | Filter completed records and reconcile quantities against opening stock. | Compare the report to a known set of synthetic transactions. |

### First analysis meeting

1. The project lead brings the current brief if available. Compare it with R01–R06 in the guide and mark each item confirmed, changed or open. Agree who can view customer data and who can run reports.
2. Together, draw the current paper process and proposed BPMN flow with staff and system lanes. Decide whether staff fulfil an existing prescription or create a request. Identify the exact event that changes stock.
3. The frontend lead sketches lookup, verification, inventory and reporting. Chamara draws the ERD and writes example API responses for a success and a refusal. Walk the same fictional case through all three models.
4. The project lead records decisions, unresolved questions, owners and review dates in Jira. Finish when everyone can predict the resulting screen, database changes and report for each outcome below. Escalate disputed assessment rules to the lecturer.

## 2. Proposed workflow and boundaries

Assume one store per request. Drafting a request reserves no stock. The API determines whether verification is required. A failed check ends the request. A successful check permits confirmation only if the customer and stock are still eligible. An unavailable item blocks the whole request. These are design proposals pending agreement.

| Starting condition | Action | Expected result |
| --- | --- | --- |
| C001 registered, M101 flagged, A has 10 usable units, B has 24 | Request one unit at A | Staff see an ID prompt. A remains at 10 and B at 24. |
| Same pending request | Fail the check | No completion, stock change or completed report entry. |
| Fresh request with the same data | Pass the check and confirm | A falls to 9 and shows a warning. B stays at 24. One completed record appears. |
| Same completed request | Retry after a lost response | Return the existing result. A stays at 9. |
| Two eligible requests and one usable unit | Confirm concurrently | Exactly one succeeds. The other reports insufficient stock. Balance is zero. |

**Minimum scope.** Demonstrate all six working requirements with fictional customers, stores, medicines and batches. Start with seeded records and one medicine per demonstration. Confirm whether customer registration, stock receipts and multiple items must be editable before treating them as optional. Exclude payments, delivery, external health services and automated clinical decisions.

**MSc focus.** Trace one rule across BPMN, screen, API, database and tests. Compare checking stock when the screen loads with rechecking it inside the confirmation transaction. Run two competing confirmations on the same fixture and record actual outcomes. Explain the trade-off between immediate availability information and the extra complexity of reserving stock. Use this evidence in the design discussion.

## 3. Responsibilities and architecture

| Team member | Agreed focus | Proposed deliverables |
| --- | --- | --- |
| Chamara | Backend | ASP.NET Core Web API, API contract, relational schema and migrations, seed data, transaction rules and integration tests. Confirm database ownership together. |
| Frontend developer | Frontend | Wireframes, staff screens, API integration, accessible prompts, failure and retry behaviour, UI tests. |
| Project lead | Project management | Maintain priorities with the team, facilitate Scrum events, map requirements to BPMN, coordinate acceptance tests, capture feedback and organise submission evidence. |

Agree who takes Product Owner and Scrum Master accountability at the first meeting. One option is the project lead as Product Owner and a developer as Scrum Master. All three estimate, review and demonstrate work, and each keeps a private contribution log.

**Azure hosting plan.** Deploy the frontend and ASP.NET Core API as separate Azure App Service apps. Only the API connects to the managed database. The frontend and API agree example JSON and errors before building each feature. PHP/HTML versus Next.js remains open. Check the current brief and subscription limits before provisioning.

**Backend decision approved by Chamara.** Use .NET 10, EF Core 10 and the [MySql.EntityFrameworkCore provider](https://www.nuget.org/packages/MySql.EntityFrameworkCore) with local MySQL 8.4 and [Azure Database for MySQL Flexible Server](https://learn.microsoft.com/en-us/azure/mysql/flexible-server/concepts-supported-versions). Check the version against the current brief before implementation. Plan GitHub Actions for CI/CD.

1. Map the agreed ERD to C# entities and DbContext configuration. Generate a migration and review its keys, constraints and indexes.
2. Apply it to a clean local database and test with fictional records. Commit the migration and model snapshot alongside the API.
3. For Azure, configure API connectivity and credentials outside Git. Generate and review a [migration SQL script](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying) for the target schema version, apply it once during deployment and verify customer lookup and stock confirmation.

For confirmation, load the pending request, check the staff decision and update eligible stock inside one database transaction. Guard against duplicate completion and negative balances. Link each deduction to its batch and request so the report can be checked independently. Roll back all changes if any write fails. Decide how to handle expiry dates, batch order and store totals before writing the inventory tests.

## 4. Jira backlog

Use a Scrum board with epics for Customer records, Fulfilment, Inventory and Reporting. The IDs below are planning references. Jira will assign its own keys. Points are relative estimates for team discussion. Split each story into UI, API, data and acceptance tasks where relevant.

| Story | User story | Acceptance test | Guide | Sprint / points |
| --- | --- | --- | --- | --- |
| US01 | As counter staff, I want to identify a registered customer so I can start the right request. | C001 opens a request. An unknown or unverified ID cannot proceed. | R01 | 1 / 3 |
| US02 | As counter staff, I want to review customer details so I can check the record before proceeding. | Show address, date of birth, age, conditions, allergies and two history items for C001 only. Check age on a birthday. | R02 | 1 / 3 |
| US03 | As counter staff, I want to see my store's stock so I can tell whether a medicine is available. | Show two batches with different expiry dates in A and a separate balance in B. | R03 | 1 / 3 |
| US04 | As counter staff, I want a prompt for flagged medicines so I can record the ID decision. | Ordinary items skip the prompt. Missing or failed verification blocks confirmation through the API as well as the UI. | R05 | 2 / 3 |
| US05 | As counter staff, I want a single confirmation so a retry cannot charge stock twice. | Run the successful, repeated, concurrent and failed-save cases. Check balances and completed records after each. | R01, R03 | 2 / 5 |
| US06 | As store staff, I want a warning below ten units so I can plan replenishment. | With the agreed store total, 11 and 10 show no warning. 9 and 0 show one. | R06 | 2 / 2 |
| US07 | As a manager, I want to filter prescriptions so I can investigate a transaction. | Test date, customer and medicine filters individually, then together. Verify empty results and exclude failed requests from completed totals. | R04 | 3 / 5 |

**Board workflow.** Backlog → Ready → In progress → Review → Acceptance test → Done. Flag blocked work with a reason and owner. A story is ready when its rule, sample data, dependencies and expected results are clear. Move it to Done after peer review, integrated demonstration, passing tests and updated documentation. Link actual commits, screenshots and test results to the ticket.

## 5. MSc readiness review and sprint options

**Assessment as of 25 December 2026.** The [requirements and user stories](Business-Requirements-and-User-Stories.md) describe a suitable Level 7 problem. The strongest part is the relationship between identity checks, concurrent stock changes across stores and accurate reporting. The current evidence demonstrates analysis. A working product, evaluation and individual learning remain to be demonstrated.

| COMP70047 outcome | Evidence available | Evidence still needed |
| --- | --- | --- |
| LO1 · Explain enterprise development in theory and practice | Six case requirements, proposed process, data relationships and acceptance examples. | Draw the BPMN, ERD and wireframes. Trace US05 from a business rule through the models to an observed outcome. Explain why checking availability at confirmation was chosen over reserving stock earlier. |
| LO2 · Manage, design and implement a complex system | Prioritised backlog, three team roles, planned architecture and test scenarios. | Demonstrate integrated increments, record a real review that changes a backlog item, and have another member reproduce the system from the installation guide. |
| LO3 · Reflect on personal development | The plan identifies opportunities to collect evidence. | Each member should keep a private account of a decision, what happened, feedback, an adjustment and its effect. Use actual examples in the individual report and complete the required assessments. |

The module descriptor (COMP70047.pdf, pp. 1–3) establishes Level 7 and the outcomes. Assignment.docx image 16 emphasises a high-priority prototype. Image 9 also rewards breadth relative to team size and time, usability and maintainability. These older extracts do not establish the current marking bands or a minimum sprint count. Verify the current brief, particularly the permitted stack and whether customer editing and stock receipts are compulsory.

### Calendar and capacity

Assume two weeks per sprint starting Monday 28 December 2026. The confirmed deadline is 10 February 2027. The team’s earlier release target is 5 February.

| Sprints | Calendar finish | Implication |
| ---: | --- | --- |
| 2 | 24 January | Recommended commitment if only four weeks of team time are available. Include reporting and handover in Sprint 2. |
| 3 | 7 February | Fits the submission date. Complete the release and review by 5 February before semester closure. |
| 4 | 21 February | Too late. Four weekly sprints would fit the same four weeks if the team wants more review cycles. |
| 5 | 7 March | Too late. |
| 6 | 21 March | Too late. Six weekly sprints would fit six weeks if the team can sustain the extra meetings. |

### Two-sprint option for limited availability

The original seven stories total 24 provisional points. Simply moving US07 into Sprint 2 changes the split from 9 / 10 / 5 to 9 / 15. The team has no measured velocity. Split the work below and re-estimate with each member’s actual availability, including tests, writing and review time.

| Sprint | Working increment | Review and evidence |
| --- | --- | --- |
| 1 · 28 Dec–10 Jan | US01–03 with seeded records, a minimal US04 prompt and the successful path of US05. Use one product, one request and two stores. | Demonstrate the UI calling the API against a real database. Show a missing check blocking supply, then a verified request changing A from 10 to 9 while B stays at 24. Retain models, a test result and feedback. Keep incomplete stories open. |
| 2 · 11–24 Jan | Finish US04–05 refusals and recovery, US06 warnings and US07 filters. Start the report against known fixtures on day one. | Demonstrate rejection, safe retry, two requests for one unit and reconciliation by date, customer and item. Record the response to Sprint 1 feedback. Repeat installation independently and package the release. |

**Team allocation.** Chamara leads the transaction and database tests. The frontend developer owns the staff journey, errors and one Playwright walkthrough. The project lead maintains the backlog and BPMN, prepares expected report rows, runs acceptance checks and verifies installation. All three review the increment and record their own contributions.

**Scope protection.** Keep all six case requirements represented. Defer multiple items, investigation dashboards, broader browser coverage and Azure deployment if optional. Use seeded data only if acceptable. If maintenance is required, prioritise US08 and US09 over optional infrastructure. If a third sprint becomes available, use observed gaps to choose improvements. Record only sprints actually conducted.

### Original three-sprint option

These dates assume a 28 December 2026 start. Check holiday availability before committing. The SAIS lists semester closure on 6 February and submission on 10 February. Target a complete release by **5 February**. Reserve the remaining days for submission checks.

| Sprint | Goal and dependencies | Review demonstration and evidence |
| --- | --- | --- |
| 1 · 28 Dec–10 Jan | Analyse first. Confirm scope and stack, agree the contract and seed data, then integrate US01–03. | Look up C001 and show stock at A and B from the database through the API and UI. Retain BPMN, ERD, wireframes, initial backlog and feedback. |
| 2 · 11–24 Jan | Use the first increment to implement US04–06. Agree stock and verification rules before confirmation work. | Show a refused request and a successful 10-to-9 deduction. Demonstrate retry safety and store isolation. Retain test output and updated models. |
| 3 · 25 Jan–7 Feb | Use completed records for US07. Integrate reports early. Finish regression tests, independent installation, release and review by 5 Feb. | Reconcile reports, demonstrate the full journey from a clean checkout, record release revisions and rehearse possible viva questions. |

**Test automation.** Add the [Playwright and integration checks](Testing-Strategy.md) as subtasks of US01–US07. Include the work in refinement estimates. Track unimplemented checks separately from passing tests.

**Recurring events.** Plan the sprint goal and capacity together on day one. Hold a 15-minute Daily Scrum each working day. Refine upcoming stories mid-sprint. Review the working increment with available stakeholders, then run a retrospective and assign one improvement to check next sprint. Record actual attendance, decisions and changes. If capacity falls, defer optional features first.

**Assessment evidence.** Draft the 2,000-word group material alongside each increment. Each member should log one decision, their contribution, supporting evidence, feedback and a change in practice each sprint for the 1,500-word individual report. On 8–9 February, verify the submission files, LMS time and upload receipts. Use the [submission checklists](COMP70047-Assignment-Guide.md#7-submission-checklists).
