# COMP70047 Enterprise Systems | Assignment guide

**Working version 0.3 · COMP70047 · November 2026 semester · Three-person project**

The team needs to demonstrate a working enterprise application, explain how Scrum shaped the delivery and leave enough evidence for another team to continue the work. Each student also needs to show what they contributed and learned. Keep evidence from the first meeting. Half the module mark comes from the individual assessment.

**Confirmed schedule.** The November 2026 Student Assessment Information Sheet (SAIS), page 1, lists both assessments below for MSC2621CSC, MSC2661CSC and MSC26A1CSC. Both are issued in Week 4 and due in Week 15 on **10 February 2027**. The semester closes on 6 February. Check the LMS for the exact submission time and upload arrangements. A viva is possible.

**Start with [system analysis and the Jira delivery plan](System-Analysis-and-Sprint-Plan.md).** The team intends to build a frontend, API and database in two-week Scrum sprints. Analyse the workflow and agree the acceptance tests first. The Drugs 4U case and technology restrictions come from older materials marked Semester 2, 2025. Verify them and the marking grid against the current brief.

## 1. What counts towards the mark?

| Assessment | Weight | Words | What to demonstrate |
|---|---:|---:|---|
| Group mini project | 50% | 2,000 | Design and deliver an enterprise system using Scrum. Supply the code, models, project plan and installation instructions. |
| Individual written report | 50% | 1,500 | Explain your contribution, assess your development and complete peer and self-assessment forms. |

The descriptor gives 2,000 words for the group component. Ask which documents count towards that total before dividing the writing. The screenshots show a single group submission. They do not establish a separate 2,000-word essay for each student.

| Learning outcome | Evidence worth collecting |
|---|---|
| LO1 — Understand enterprise development in theory and practice | Explain why a process rule leads to a particular design. Trace one rule from BPMN to data model, interface and test. |
| LO2 — Manage, design and implement a complex system | Show the plan, prioritised backlog, working increments, technical decisions, feedback and reproducible handover. |
| LO3 — Reflect on work, new skills and personal development | Use your own examples, team feedback and relevant reading to explain what changed in your practice. |

### What the older marking pages reveal

The visible group rows allocate 10 marks for implementation scope, 5 for quality and effectiveness and 5 for maintainability. They also refer to Scrum practice and improvement. The remaining group rows are incomplete. Do not infer their weights. Scope is judged against effective team size and available time. A complete, demonstrable customer journey is a good first target.

The older individual grid shows 10 marks for tutor and peer assessment, 30 for retrospective discussion and 10 for retrospective actions. It warns that weak individual participation can reduce group-section credit. Check all of these details against the current rubric.

## 2. Working case study

Pharma V develops software for pharmacies. Its client, Drugs 4U in Staffordshire, wants a Prescription Management System to replace paper processes across its stores. The prototype should show how a registered customer's medicine request is checked, recorded against the correct store and made available for reporting.

### Requirements and acceptance evidence

The middle column summarises the supplied case. The right column proposes tests for the team to agree. IDs are local references for the backlog.

| ID | Case requirement | Suggested demonstration |
|---|---|---|
| R01 | Allow a registered customer to purchase medicine after checking their data. | A verified customer proceeds. An unknown or unverified customer cannot complete a purchase. Neither failure changes stock. |
| R02 | Keep name, address, age, date of birth, medication history, allergies and medical conditions. | Retrieve a synthetic customer with two historical items and an allergy. Display the correct age immediately before and on a birthday. Confirm whether a stored age is required. |
| R03 | Track medicine name, quantity and expiry date separately for each store. | Show the same medicine in two stores with different quantities and two expiry dates in one store. Updating one store leaves the other unchanged. |
| R04 | Report prescriptions by date, customer and stock item. | Use records with known dates, customers and items. Check each filter separately, combined filters if agreed, and an empty result. |
| R05 | Flag products requiring a date-of-birth ID check and alert counter staff. | Select a flagged product and show the staff prompt. Select an ordinary product and confirm the prompt is absent. Agree how a failed check is handled. |
| R06 | Show an on-screen alert when stock is below 10. | Test 11, 10, 9 and 0 units. Only 9 and 0 meet the stated threshold. Confirm when the alert appears and how stock is totalled. |

**Scope boundary.** The lecture activity about online ordering and home delivery is a separate exercise. Payment gateways, deliveries, external health service integration and automated clinical decisions are outside this working backlog unless the current brief adds them. Use fictional records throughout.

## 3. Walk through one transaction

Use fictional customer C001, product M101 and stores A and B. Set the ID-check flag on M101. Start with 10 units in A and 24 in B. The following illustrates a proposed staff-assisted workflow. The point of stock deduction and the handling of failed ID checks still need agreement.

| Step | Staff or customer experience | API and data behaviour |
|---|---|---|
| 1 | Staff select store A and find C001. | Load the customer and check registration. Return only the fields needed for the task. |
| 2 | The customer requests one M101. | Check the customer record, product rule and store stock. Return an ID-check requirement. No deduction yet. |
| 3 | The counter screen asks staff to verify ID. | Keep the request pending. A failed check stops this example without a completed purchase. |
| 4 | Staff record a successful check and confirm. | Recheck availability and save the order, item and stock change together. Record who confirmed the check without storing an ID image. |
| 5 | Staff see a low-stock warning for A. | A now has 9 units. B still has 24. The API supplies the warning and quantity. The frontend displays them. |
| 6 | Staff run the report. | Locate the completed record by date, C001 or M101. A repeated confirmation must not create another record or reduce stock again. |

**Why this example matters.** One demonstration covers registration, verification, fraud prevention, store isolation, inventory, reporting and the UI handoff. It also exposes a question for the lecturer. Does a prescription exist before a purchase, or does the prototype create both together?

### BPMN and wireframe plan

Use the following as a sketch for Bizagi. Produce a BPMN model separately if the current brief requires it.

- Use a customer pool and a pharmacy pool with counter staff and system lanes. Use message flows between pools and sequence flows within the pharmacy.
- Start with a request. Retrieve the customer, verify the record and check the requested product. Label the exits from each decision. Show the failed verification outcome.
- If ID is required, alert staff and record the result. Merge successful paths before checking stock. Include an unavailable-stock outcome.
- After confirmation, update stock, evaluate the threshold and show any warning before ending. Model reporting as a separate process because it can occur later.
- Sketch a customer search screen, a request and ID-check screen, store inventory and a report screen. Include missing data, failed checks and empty results. Link each screen to the relevant R-number.

## 4. Technology decision record

| Area | Current position | Decision needed |
|---|---|---|
| Backend | Chamara selected C# and ASP.NET Core Web API on .NET 10. | Confirm a separate .NET service is allowed by the current assessment. |
| Database | Chamara selected MySQL 8.4 locally and on Azure Database for MySQL Flexible Server, with EF Core 10 Code First and MySql.EntityFrameworkCore. | The older assignment specifies MySQL 9.2. Confirm 8.4 is acceptable before committing migrations. |
| Frontend | Team decision pending between PHP/HTML and Next.js. | The older assignment specifies PHP/HTML. Confirm whether alternatives are permitted before choosing Next.js. |
| Hosting | Team plan for Azure App Service with separate frontend and API apps and a managed database. | Verify subscription access, costs and whether the older Abyss localhost requirement still applies. Keep local setup reproducible. |
| Repository | [EnterpriseSystems-2026/prescription-management-api](https://github.com/EnterpriseSystems-2026/prescription-management-api) | Keep the initial backend in one repository. Additional repositories are a team decision. |

The module descriptor mentions Visual Studio and SQL Server as development resources. That reference alone does not settle the database requirement. The older brief names technologies explicitly but does not explain whether a separate API is permitted.

**Delivery choices.** Use GitHub Actions for CI/CD. Start with build and automated tests. Azure deployment depends on access and configuration. Playwright is proposed for browser acceptance tests.

**Question to send to the lecturer**

> Could you confirm whether our cohort is using the Drugs 4U case and whether MySQL 9.2, PHP/HTML and Abyss on localhost are compulsory? May we use Azure App Service for an ASP.NET Core API and PHP or Next.js frontend, with Azure Database for MySQL 8.4 and a reproducible local setup?

## 5. Backend design for discussion

Start with one API and one relational database. Keep business rules in the API so that the same checks apply whichever UI the team chooses. Agree a small OpenAPI contract with the frontend developer before implementing screens. Keep database access behind the API.

### Candidate data model

| Entity | Key relationships and purpose |
|---|---|
| Customer | Customer ID, name, address, date of birth and registration status. Derive age for display unless storage is required. |
| CustomerAllergy and CustomerCondition | Multiple entries per customer. Clarify how to distinguish an unknown history from a confirmed empty history. |
| Medicine | Medicine ID, name and a flag indicating the need for a staff ID check. |
| Store and StockBatch | Each batch belongs to a store and medicine, with quantity and expiry date. Agree whether the threshold uses total usable units per store. |
| Prescription and PrescriptionItem | One customer and store per prescription in this draft. Each item links to a medicine and quantity. Confirm whether a separate order or dispensing record is needed. |
| VerificationEvent | Request, staff reference, check type, outcome and time. Keep only the minimum evidence needed for the prototype. |
| StockMovement | Optional record of quantity changes linked to the relevant batch and transaction. Useful for explaining the stock balance. |

Medication history can be derived from completed records for the demo. If the case requires pre-existing medication, agree how to capture it separately. The ERD should show primary keys, foreign keys, cardinalities and required fields. It should match the implemented schema.

### Proposed API contract

| Operation | Purpose | Requirement |
|---|---|---|
| GET /customers/{id} | Retrieve the permitted customer details and registration status. | R01–R02 |
| GET /customers/{id}/medication-history | Show previous medication records. | R02 |
| GET /stores/{id}/inventory | List stock, expiry information and low-stock flags for the selected store. | R03, R06 |
| POST /prescriptions | Validate a request and return an ID and any required checks. | R01, R05 |
| POST /prescriptions/{id}/verifications | Record the staff decision for the pending request. | R05 |
| POST /prescriptions/{id}/confirm | Complete an eligible request once and return updated stock warnings. | R01, R03, R06 |
| GET /reports/prescriptions | Filter by date range, customer ID and medicine ID. | R04 |

These routes cover the first demonstration. Agree who creates customers and replenishes stock before adding maintenance endpoints. Use seeded data for the first walkthrough if accepted.

### Backend tests to retain as evidence

Use the [testing strategy](Testing-Strategy.md) to connect these checks to Jira stories and planned Playwright journeys.

- Verify that a direct API call cannot bypass a required staff check. Test an unknown customer and a missing product.
- Confirm that two simultaneous requests for the last unit cannot both succeed. Simulate a failed save and check that the balance and completed records remain consistent.
- Test repeated confirmation, stock boundaries, store isolation, date boundaries and reports containing multiple items. Agree how expired stock is treated.
- Restrict operations by the agreed roles. Keep secrets out of Git and customer details out of diagnostic logs. Use synthetic records in demonstrations, tests and screenshots.
- Give the frontend team example success, pending-check, unavailable-stock and validation-error responses. Record the expected screen behaviour alongside each response.

## 6. Scrum delivery and project plan

The descriptor requires Scrum and phased feedback. The team has three members. Chamara leads the backend, a second member leads the frontend and a third manages the project. Chamara is the proposed database lead. The [delivery plan](System-Analysis-and-Sprint-Plan.md) maps the following stages to Jira stories, acceptance tests and two planned two-week sprints. Confirm the LMS templates and record actual dates as work occurs.

| Stage | Goal | Evidence to retain |
|---|---|---|
| Group formation | Confirm the brief, assign Scrum accountabilities and agree the product goal. | Decision log, assumptions, initial backlog, estimates and named owners. |
| First increment | Demonstrate customer lookup and a basic request from screen to API using sample data. | BPMN draft, wireframes, ERD, API examples, tests and feedback. |
| Second increment | Complete ID checking and store-specific stock changes. | Demo recording or screenshots, test results, reviewed changes and updated models. |
| Reporting and handover in Sprint 2 | Demonstrate reports, failed paths and a clean installation. | Report comparisons, installation test by another member, final models and review notes. |

**Project plan contents.** Break the work into requirements, process and UI design, data design, backend, frontend, integration, testing and handover. For each work package record owner, estimate, dependencies, planned dates, actual progress and risks. Use the lecture material on scheduling and cost where relevant. Confirm whether a WBS, network diagram, budget or earned value calculation must be handed in.

**Definition of done for a story.** The acceptance example passes, another member reviews the change, integration is demonstrated, relevant models and setup steps are current and the team records feedback. At each retrospective, choose an improvement, assign an owner and check its result in the next sprint.

| Risk | Practical response |
|---|---|
| The current brief changes the case or stack. | Resolve lecturer questions before creating database migrations or framework-specific UI work. |
| Frontend and backend developers interpret a rule differently. | Review one request and response example together, including a failure, before implementation. |
| The assessor cannot reproduce the demo. | Have a teammate install from a clean checkout using only the guide and sample data. |
| Individual contributions are hard to demonstrate. | Link backlog items to commits, reviews, tests, meeting decisions and feedback throughout the project. |

## 7. Submission checklists

### Group

- [ ] Confirm the current scenario, assessment instructions, marking grid, deadline, formats and word-count rules.
- [ ] Package the working prototype and all code for the agreed version. Record the exact revision of each repository.
- [ ] Include the project plan, prioritised backlog, Scrum evidence and examples of changes made after feedback.
- [ ] Include all models produced, covering data, structure, communication and UI. Check the older requirements for BPMN, ERD and HCI wireframes against the current brief.
- [ ] Provide setup instructions covering prerequisites, versions, configuration examples, database creation, fictional seed data, startup order, local URLs, tests, reset and troubleshooting.
- [ ] Verify the installation independently and reconcile the group writing with the 2,000-word allocation.

### Individual

- [ ] Complete a peer assessment for each teammate and a self-assessment using the current forms. Keep assessments private.
- [ ] Write a 1,500-word retrospective based on your own experience. Explain the role you actually held and how work was shared.
- [ ] Discuss what worked, what failed and what you would change. Relate the project to prior learning, later learning and relevant reading.
- [ ] If the older guidance applies, finish with two numbered action tables. Discuss the reasons in the report and refer to the action IDs. Check whether tables count towards the limit.

**Possible word budget** — 150 words on role and contribution, 350 on successes, 400 on difficulties, 400 on learning and alternatives, and 200 on conclusions and actions. Adjust to the confirmed counting rules.

**Personal evidence log**

| Date and story | My contribution and evidence link | Feedback or measured result | Learning and next change |
|---|---|---|---|
| To complete during the sprint | | | |

**Action table A — If we had one more sprint**

| ID | Specific action | How I would check improvement |
|---|---|---|
| A1 | | |

**Action table B — If starting a similar project again**

| ID | Specific action | How I would check improvement |
|---|---|---|
| B1 | | |

## 8. Questions to resolve in order

1. Is the pharmacy case current? Which technology choices are compulsory? Obtain the complete 2026 brief, marking grid, submission time, templates and rules on AI assistance and acknowledgement.
2. What counts towards the group word limit? Is a demo, viva, individual upload or specific packaging format required?
3. Who enters the request and verifies the customer? What information must match? What happens if ID is unavailable or rejected?
4. Are prescription, order and purchase separate records? At which step does stock change? Are cancellation, partial fulfilment or returns in scope?
5. Is low stock calculated per store, medicine or batch? Do expired units count? Which date and statuses drive the prescription report?
6. Who owns the frontend, database scripts, integration tests, models and submission? How will the team record review feedback?

## 9. Handover to Codex

Use the following prompt when the team is ready to move into the backend repository.

> Read this guide and inspect the repository. Compare the latest lecturer brief and slides with the working case before proposing code. Report changes by requirement ID, especially prescribed technologies and marking criteria. Follow the backend decisions in section 4 and flag conflicts with the current brief. Keep the frontend open until the team decides. First propose a small end-to-end story, its API contract, synthetic test data and acceptance tests. Do not invent project evidence, completed work, tutor approval or personal reflections.

When new material arrives, log the source, page, affected requirement, previous interpretation, revised decision and owner. Keep the older evidence available so the group can explain why the design changed.

## 10. Source register

| Supplied material | How it was used |
|---|---|
| SAIS_Nov2026_MSC2621CSC, MSC2661CSC, MSC26A1CSC.pdf, p. 1 | Confirmed assessment types, word counts, weights, issue and submission weeks, deadline and semester closure. |
| COMP70047.pdf, pp. 1–3 | Module facts, assessment weights, word counts, Scrum, handover, assessment forms and learning outcomes. |
| COMP70047.pdf, p. 4 | Development resources and enterprise team context. |
| Assignment.docx, embedded images 7–8 | Pharma V and Drugs 4U case, customer records, inventory, reporting and alerts. |
| Assignment.docx, images 9–11 and 14–17 | Partial older marking tables, retrospective guidance, prototype goal, backlog and submission extracts. |
| Assignment.docx, images 12–13 and 18 | Older modelling and technology instructions. |
| bizagi-Model.docx | Process boundaries, activities, gateways, events, sequence and message flows. |
| Prject Managemnt Lecture.docx | Scope, work breakdown, estimation, scheduling, Scrum and cost management. |
| Project Managment(1).docx | Project lifecycle, planning, constraints and stakeholder expectations. |

The Word files largely contain screenshots. Image numbers identify embedded pictures, not page numbers. Some edges and rubric rows are cropped. The proposed API, tests, workflow, estimates of writing space and delivery stages are planning aids created for this guide.
