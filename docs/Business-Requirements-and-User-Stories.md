# Prescription Management System | Business requirements and user stories

**COMP70047 Enterprise Systems · Analysis draft 1 · For team and lecturer review**

Pharma V is designing an in-store system for Drugs 4U, a pharmacy business in Staffordshire. The most useful first demonstration is a transaction that staff can explain afterwards. Who was verified? Which check was required? Which store supplied the item? Can a manager reconcile the prescription with the stock change?

**Recommendation.** Build one staff-assisted journey across two fictional stores. Demonstrate a refusal, a successful confirmation and a retry. Include a report that proves the successful transaction appears once. This exercises all six case requirements and gives a three-person team a manageable way to evaluate correctness.

[Business requirements](#3-business-requirements) · [Process](#4-process-and-business-rules) · [Stories](#5-user-stories-and-acceptance-criteria) · [Data](#6-information-and-reporting) · [Review decisions](#9-decisions-for-the-first-review)

## 1. Evidence and limits

| Evidence from the local Lectures folder | What it supports |
| --- | --- |
| Assignment.docx, embedded images 7–8 | Pharma V, Drugs 4U, replacement of paper records and the six business requirements below. |
| Assignment.docx, images 12–13 and 15–18 | Earlier instructions on Scrum, a prioritised prototype, backlog refinement, BPMN, ERD, HCI wireframes and submission. Some extracts explicitly say Semester 2, 2025. |
| COMP70047.pdf, pp. 2–3 | Scrum, phased feedback, code, system models, reproducible installation, project plan, peer and self-assessment, individual learning and reflection. |
| SAIS_Nov2026_MSC2621CSC, MSC2661CSC, MSC26A1CSC.pdf, p. 1 | Both components due 10 February 2027, Week 15. Group mini project 2,000 words and individual report 1,500 words, each worth 50%. |
| bizagi-Model.docx, images 2–3, 6–13 | Process boundaries, participants, events, tasks, decision gateways and flow rules used in section 4. |
| Prject Managemnt Lecture.docx, images 4–16 | Scope, deliverables, work breakdown, backlog, dependencies, capacity and cost. The online ordering and delivery exercise in image 10 is a separate scenario. |
| Project Managment.docx, images 3–9 | Scope, time and cost trade-offs, incremental delivery, project planning and stakeholder expectations. |

**Evidence boundary.** The schedule and descriptor establish assessment expectations. The pharmacy case is the working basis pending the current brief. R01–R06 paraphrase that case. The roles, detailed rules, examples, priorities and acceptance thresholds below are proposals for validation. No interviews, observed business failures, measured improvements or passing tests are claimed.

The team selected ASP.NET Core on .NET 10, EF Core 10 Code First, MySQL 8.4 and Azure hosting. The earlier materials specify MySQL 9.2, PHP/HTML and Abyss localhost. Confirm the permitted environment before implementation. The frontend choice remains open. See the [assignment guide](COMP70047-Assignment-Guide.md) for the decision record.

## 2. Business problem and scope

The case confirms paper processes across stores. It does not describe the paper forms, staff permissions or timing of stock updates. Use the following **current-process hypothesis** in a walkthrough with the lecturer or client representative.

| Likely activity today | Question to validate | Proposed change and observable outcome |
| --- | --- | --- |
| Staff locate a customer record. | How do staff distinguish two customers with the same name? | Select by stable ID, verify details and show only the selected history. |
| Staff check the requested item. | Where is the date-of-birth ID rule recorded? | A flagged product prompts staff before completion. An ordinary product skips that extra check. |
| Staff inspect stock and record supply. | Are quantities recorded by store, batch or both? | Show usable quantities by store. A completed transaction changes only the supplying store. |
| A manager collates prescription records. | Which date and status count in a report? | Reproduce a known set of completed transactions from three independent filters. |

### Stakeholders and proposed access

| Participant | Goal and permitted actions | Boundary to check |
| --- | --- | --- |
| Registered customer | Requests medicine and supplies identifying information to staff. | External participant. No self-service account assumed. |
| Counter staff | Find and verify a customer, review relevant information, select items, record the ID outcome and confirm at their assigned store. | No override of failed checks or direct stock edits. Confirm who may view health details. |
| Inventory staff | View batches, quantities, expiry dates and warnings for authorised stores. | No customer health details. Receiving stock is an extension. |
| Manager | Review completed prescriptions and reconcile quantities for authorised stores. | Reports omit allergies, conditions and ID evidence. Cross-store access requires an explicit grant. |
| Drugs 4U representative | Validates the process and what counts as a successful demonstration. | Confirm who represents the client during coursework. |
| Pharma V project team | Elicits requirements, produces the working increment and records feedback. | Project responsibilities do not automatically grant application permissions. |

**Minimum demonstration.** Use fictional registered customers, two stores, two products, multiple batches, prior medication records and staff with different permissions. Start with one medicine per request. Include a positive whole-unit quantity, verification, a visible warning and reporting. Validate whether seeded customer and inventory records satisfy the maintenance requirement.

**Outside this iteration.** Online ordering, delivery, payment processing, prescriber integration, clinical recommendations and real patient data are excluded. A purchase means recording a completed supply in this prototype. It does not represent payment settlement or clinical authorisation.

## 3. Business requirements

The existing R identifiers stay stable across the [sprint plan](System-Analysis-and-Sprint-Plan.md) and [testing strategy](Testing-Strategy.md). All six are high priority for the working case. The right-hand column defines proposed acceptance evidence.

| ID | Business requirement and value | Demonstration of success |
| --- | --- | --- |
| R01 | Allow registered customers to purchase medicine after checking their data, so supply is attributed to the right person. | A verified customer completes a request. Unknown, unregistered and mismatched customers cannot complete one. No rejected attempt reduces stock. |
| R02 | Maintain name, address, age, date of birth, medication history, allergies and medical conditions so staff can review the relevant record. | Retrieve every field for the selected customer, distinguish missing information from a confirmed empty history and show one new entry after completion. |
| R03 | Track medicine name, quantity and expiry per store so staff can determine availability. | Display two expiry dates for the same item at A and an independent balance at B. Reconcile opening stock, deductions and closing stock. |
| R04 | Report prescriptions by date, customer and stock item so managers can investigate activity. | Compare actual record IDs and quantities with the expected report in section 6, including a zero-result query. |
| R05 | Flag products requiring a date-of-birth ID check and alert counter staff to support fraud prevention. | Show the prompt for flagged items only. Demonstrate the proposed response to missing or failed ID. Record the outcome without an ID image. |
| R06 | Display an on-screen alert when stock is below 10 so staff can identify shortages. | Show a warning at 9 and 0, none at 10 and 11. A warning at one store leaves another store’s display unchanged. |

R05 and R06 are the examples given under risk management. A recorded check documents a staff decision. It cannot establish whether an identity document was genuine. Ask whether the current brief requires additional fraud controls.

## 4. Process and business rules

### Proposed BPMN specification

Use a customer pool and a Drugs 4U pool with counter staff and system lanes. Draw message flows between pools and sequence flows within the pharmacy. Use exclusive gateways for the alternatives below. This specification is a starting point for the Bizagi model.

| Step | Lane and activity | Decision or next event |
| --- | --- | --- |
| P1 | Staff receive the request and confirm the active store. | Start on customer request. A staff member without store access stops here. |
| P2 | System retrieves the customer. Staff compare the agreed identifying details. | Unknown, inactive or mismatched → end without supply. Verified → P3. |
| P3 | Staff select the medicine and quantity. System validates the product and displays the store balance. | Invalid entry → correct or cancel. Valid → P4. |
| P4 | System evaluates the product flag. | ID required → P5. Otherwise → P6. |
| P5 | Staff request evidence from the customer and record the outcome. | Passed → P6. Failed or unavailable → end without supply. No decision yet → remain pending. |
| P6 | Staff review the customer, store, item and quantity. | Cancel → end without supply. Confirm → P7. |
| P7 | System rechecks eligibility and usable stock, then saves completion and deductions together. | Insufficient stock → show shortage and stop. Failed write → no partial result. Successful commit → P8. |
| P8 | System returns the reference and remaining balance. Staff see any low-stock warning. | End with one completed supply. |

**Separate reporting process.** A manager opens the report, selects an authorised store and filters, then requests results. The system validates the date range, applies the permitted store scope and returns rows or an explicit empty result. The manager can inspect a transaction by reference. Running a report never changes stock.

### Request lifecycle

| State | What it means | Allowed next outcome |
| --- | --- | --- |
| Draft | Staff are entering details. No stock is reserved. | Pending ID, ready or cancelled after validation. |
| Pending ID | A flagged medicine needs a staff decision. | Passed → ready. Failed or unavailable → refused. Staff may cancel. |
| Ready | The current details meet the checks. Availability can still change. | Completed, cancelled or blocked by a new shortage. An edit returns to draft for revalidation. |
| Refused or cancelled | The attempt ended without supply. | No confirmation. A new attempt requires fresh checks. |
| Completed | One committed transaction exists. | Retries return the same reference. Corrections or returns require a separate agreed process. |

A shortage leaves the request uncompleted. Staff may cancel or revise it. A timeout gives the screen an **unknown outcome**. Retrieve the original request before retrying. A timeout alone is insufficient evidence of failure.

### Rules the team must agree

- **BR1 · Customer verification.** Registration and a successful match are separate conditions. For the walkthrough use customer ID plus staff confirmation of name and date of birth. A product ID prompt is an additional check.
- **BR2 · Check validity.** Bind the check to the request, customer, store and item details. Clear prior approval if any of those details or the quantity changes. Recheck the current product rule at confirmation.
- **BR3 · Available units.** Sum eligible batch quantities for one store and medicine. For the example, exclude batches with an expiry date earlier than the store business date. Confirm treatment of the expiry day. Choose the earliest eligible expiry first, then batch ID for ties.
- **BR4 · One effect per request.** No deduction during lookup or verification. On confirmation, either all required units and the completion are recorded together or neither changes. A different request competing for the last unit must independently pass availability checks.
- **BR5 · Warning.** Show the current warning on inventory lookup and after confirmation. A balance below ten is a warning. Insufficient usable quantity blocks completion. A balance of nine still permits an eligible request for one unit.
- **BR6 · Reporting.** Use completion time in the store’s local calendar, with both selected dates included. Filter by customer and medicine IDs. Count each completed reference once. Exclude drafts, refusals and cancellations from completed totals.

## 5. User stories and acceptance criteria

US01–US07 are the existing core stories. Their sprint assignments match the two planned Jira sprints. The criteria below can be copied into Jira during refinement. The additional stories have no sprint commitment.

### US01 · Verify a registered customer

**Sprint 1 · R01 · Customer records**

As a counter staff member, I want to find and verify a registered customer so that I start the request against the correct record.

- **AC1.** Given C001 is active, when I find C001 and confirm matching details, then I can start a request at my assigned store.
- **AC2.** Given a previous record is visible, when I enter an unknown ID, then the previous record clears and I cannot continue under that identity.
- **AC3.** Given an inactive record or a failed match, when confirmation is attempted directly, then no completion, history entry or stock change occurs.

### US02 · Review the customer record

**Sprint 1 · R02 · Customer records · Requires US01 lookup**

As authorised counter staff, I want to review the selected customer's details and history so that I can distinguish the record from others with similar names.

- **AC1.** Given two people share a name, when I select C001, then I see only C001's name, address, date of birth, age, two previous medications, allergy and condition.
- **AC2.** Given a fictional birth date of 15 January 2000, then age is 26 on 14 January 2027 and 27 the following day. Derive age from date of birth unless the brief requires storage.
- **AC3.** Given allergy information has never been recorded, then the screen shows “Unknown”. A reviewed record with no reported allergies displays a distinct message.
- **AC4.** After US05 completes, the new medicine appears once in history. A refused attempt adds nothing.

### US03 · Inspect stock by store and batch

**Sprint 1 · R03 · Inventory**

As an inventory staff member, I want to see batch quantities and expiry dates so that I can explain which stock is available at my store.

- **AC1.** Given the fixture in section 6, when I open A, then I see the medicine name, three batches, 15 physical units and 10 usable units.
- **AC2.** When an authorised user switches to B, then the screen shows 24 usable units and no A batches. A user restricted to A cannot retrieve B by changing the store identifier.
- **AC3.** When all batches are expired, then the available quantity is zero and the screen distinguishes expired stock from an unknown medicine.

### US04 · Record a required ID check

**Sprint 1 · R05 · Fulfilment · Requires US01 and product data**

As counter staff, I want a visible prompt when a product requires date-of-birth evidence so that I know when an additional check is required.

- **AC1.** Given M101 is flagged, when selected, then the request stays pending until staff record an outcome. M102 is unflagged and skips the extra prompt.
- **AC2.** A missing decision prevents confirmation. Failed or unavailable evidence ends the attempt without a deduction. The stored result identifies the request, staff member, time and outcome.
- **AC3.** After a pass, changing the customer or switching to another flagged item requires fresh checks. A direct confirmation without those checks fails.

### US05 · Confirm supply exactly once

**Sprint 2 · R01, R03 · Fulfilment · Requires US01, US03 and US04**

As counter staff, I want a durable completion reference so that I can recover from an interrupted response without recording the purchase twice.

- **AC1.** Given eligibility and ten usable units in A, when I confirm one M101, then one completed reference links C001, A and M101. A has nine usable units and B retains 24.
- **AC2.** When I submit zero, a negative or fractional unit, an unknown product or more than the available quantity, then I see a specific correction and no partial supply occurs.
- **AC3.** When the same confirmation is retried after a lost response, then the original reference returns. The stock, history and completed count remain unchanged.
- **AC4.** Given one usable unit and two distinct eligible requests, when both confirm concurrently, then one completes, the other reports a shortage and the balance is zero.
- **AC5.** Given a forced failure between stock deduction and completion, then reopening the request shows no committed deduction, completed record or new history entry.

### US06 · Display a stock warning

**Sprint 2 · R06 · Inventory · Requires US03 and US05 for the live update**

As store staff, I want an on-screen low-stock warning so that I can identify the product and store requiring attention.

- **AC1.** Given 11 or 10 usable units, then no low-stock alert appears. Given 9 or 0, then the alert identifies the store, product and remaining units.
- **AC2.** When confirmation changes A from 10 to 9, then the warning appears without a manual refresh. Opening B at 24 shows no inherited warning.
- **AC3.** When a later lookup shows 10 usable units again, then the previous warning clears. The warning must be readable without relying on colour.

### US07 · Investigate prescriptions

**Sprint 2 · R04 · Reporting · Requires US05 or agreed report fixtures**

As a manager, I want to filter prescriptions by date, customer and medicine so that I can reconcile a reported transaction with store activity.

- **AC1.** Given the report fixture below, when each filter is applied independently and then together, then the returned references match the expected sets.
- **AC2.** A valid query with no matches displays zero results. A reversed date range shows a validation message. Neither displays stale rows.
- **AC3.** A manager restricted to A cannot see B's rows or counts. The report excludes private clinical details and shows the active filters, completion time, reference, store, customer ID, medicine and quantity.

### Additional stories for refinement

| ID and priority | User story | Minimum acceptance example | Dependency |
| --- | --- | --- | --- |
| US08 · Should, R02 | As authorised staff, I want to register or update a customer so that records stay current. | Create a record with a stable ID. Reject a future birth date. Update an address without changing prior transaction references. Keep same-name customers distinct. | Confirm registration authority and required fields. |
| US09 · Should, R03/R06 | As inventory staff, I want to receive a batch so that the available balance reflects deliveries. | Receive one eligible unit at A when nine remain. A becomes ten and the warning clears. Repeating the same receipt does not add another unit. | Confirm whether manual stock maintenance is required. |
| US10 · Could, R01/R03/R05 | As counter staff, I want to fulfil several items together so that one visit has one reference. | A flagged line requires verification. If one line lacks stock, no line is deducted. A successful two-line request counts as one prescription. | Decide all-or-nothing versus partial supply. |
| US11 · Should, R04/R05 | As a manager, I want to review refused checks separately so that I can investigate repeated attempts. | Show permitted refusal references and times. Exclude them from completed totals and avoid displaying document images. | Agree investigation scope, access and retention. |

If the current brief requires editable records, promote US08 or US09 and re-estimate capacity. Do not count a seeded lookup as proof that staff can maintain records.

## 6. Information and reporting

### Logical model for the ERD

| Record | Key information and relationships | Integrity rule |
| --- | --- | --- |
| Customer | Customer ID, name, address, birth date, registration status. One customer can have many requests. | Never use name as the key. Distinguish unknown history from reviewed history. |
| Allergy, condition and prior medication | Separate entries linked to one customer. Identify the source of earlier medication records. | Combine historical and completed items without duplicating a completion. |
| Staff and store assignment | Staff ID, role, permitted store IDs. Many staff may work at many stores. | Derive permitted stores from assignment. A store selector alone grants no access. |
| Medicine | Medicine ID, display name, DOB-check flag. One medicine may occur in many stores and batches. | Keep the catalogue separate from each store's quantity. |
| Stock batch | Batch ID, store ID, medicine ID, expiry date, quantity on hand. | A batch belongs to one store and one medicine. Quantity cannot become negative. |
| Request and item | Request ID, customer, store, staff, status, timestamps. Each item links a medicine and quantity to one request. | A confirmable request has at least one valid line. The first demonstration uses one. |
| Verification event | Event ID, request, check type, staff, outcome and time. | Preserve earlier outcomes. Only checks valid for the current request details can enable confirmation. |
| Completion and stock movement | A request has zero or one completion. Each deduction links a request item to a specific batch and quantity. | The sum of deductions equals the completed quantity. Every affected batch belongs to the selected store. |

**Open modelling decision.** The draft treats a completed request as the reportable prescription. If the client supplies an existing prescriber-issued record, model that separately and link each fulfilment to it. Revisit permitted quantities, repeats, report dates and the meaning of “completed” before finalising the ERD.

### Inventory walkthrough

Use 15 January 2027 as the fictional business date. Reset to the opening balances before each independent test.

| Store | Medicine | Batch | Expiry | Physical units | Usable units under BR3 |
| --- | --- | --- | --- | ---: | ---: |
| A | M101 | A0 | 14 Jan 2027 | 5 | 0 |
| A | M101 | A1 | 31 Jan 2027 | 4 | 4 |
| A | M101 | A2 | 28 Feb 2027 | 6 | 6 |
| B | M101 | B1 | 31 Mar 2027 | 24 | 24 |

For one unit, A1 drops from four to three. A has 14 physical and nine usable units. No movement touches A0, A2 or B1. For a separate five-unit request from the opening state, deduct four from A1 and one from A2. The report shows five units on **one** prescription even though two batches supplied it.

### Independent report fixture

Use a manager authorised for both stores. All times are local. These records form a separate test dataset from the inventory walkthrough.

| Reference | Date and time in January 2027 | Store | Customer | Medicine | Requested units | Outcome |
| --- | --- | --- | --- | --- | ---: | --- |
| P01 | 15 Jan 00:00 | A | C001 | M101 | 1 | Completed |
| P02 | 15 Jan 23:59 | A | C002 | M102 | 2 | Completed |
| P03 | 16 Jan 00:00 | B | C001 | M102 | 3 | Completed |
| P04 | 15 Jan 12:00 | A | C001 | M101 | 1 | Refused |

| Filter | Expected references | Completed prescriptions | Units supplied |
| --- | --- | ---: | ---: |
| All | P01, P02, P03 | 3 | 6 |
| 15 January only | P01, P02 | 2 | 3 |
| C001 | P01, P03 | 2 | 4 |
| M102 | P02, P03 | 2 | 5 |
| 15 January, C001, M101 | P01 | 1 | 1 |
| 15 January, C001, M102 | None | 0 | 0 |

## 7. Screen behaviour and quality requirements

### HCI wireframe brief

| Screen | Essential interaction | Failure or recovery state |
| --- | --- | --- |
| Customer lookup and review | Persistent store label, customer ID search, identity summary, verification action and relevant history. | Clear previous details on failed lookup. Distinguish unknown from empty records. |
| Request and verification | Show selected customer, product, quantity, usable stock and ID decision. Keep the pending reason next to confirmation. | Explain blocked actions in text. Revalidate after changes. Allow cancellation. |
| Receipt and stock | Display completion reference, quantity supplied, new balance and warning. | On timeout show “Checking request status” and recover by reference before retrying. |
| Inventory | Store and medicine filters, batch expiry dates, physical and usable totals. | Distinguish no matching item, no usable units and failed retrieval. |
| Reports | Visible filter summary, reference rows, prescription count and total units. | Clear previous results when invalid. Offer reset for an empty result. |

### Proposed non-functional acceptance targets

| ID | Quality objective | Evidence to collect |
| --- | --- | --- |
| N01 | Authorisation and confidentiality | Test unauthenticated access, an inventory user opening customer details and an A-only user requesting B. Verify no restricted data in responses, logs or screenshots. Use fictional data throughout. |
| N02 | Transaction integrity | Repeat US05 AC3–AC5 against isolated MySQL. Compare completion counts, movement totals and both store balances before and after each run. |
| N03 | Usability | Complete lookup through receipt with the keyboard. Verify labelled inputs, visible focus, readable warning text and a clear next action on refusal. |
| N04 | Responsiveness | The proposed target is for at least 19 of 20 warmed-up customer lookups display within two seconds using 1,000 fictional records. Record environment, dataset, timings and failures. |
| N05 | Traceability | Starting from one receipt, identify the request, staff decision, affected batches and report row. Prove no ID image or unnecessary medical information is present. |
| N06 | Reproducibility | A teammate uses a clean checkout, documented versions and seed instructions to reproduce the same opening balances and report totals without private developer settings. |

## 8. Delivery and evaluation

The frontend calls one API. The API enforces the rules and owns EF Core migrations. The database repository holds design notes and fictional data specifications. The Playwright repository covers visible staff journeys. Keep expected examples consistent across all four repositories.

| Work package | Lead and collaborators | Dependency and review evidence |
| --- | --- | --- |
| Scope and process | Project lead with all three members | Confirm the current brief. Record unresolved decisions, BPMN paths and backlog priorities before estimating. |
| Customer and stock view, Sprint 1 | Frontend lead and Chamara | Agree the ERD, sample records and error responses. Demonstrate US01–US04 with a same-name lookup and a store change. |
| Verification and fulfilment, Sprint 2 | Chamara and frontend lead | Agree BR1–BR5. Recheck US04 and demonstrate US05–US06 with a refusal, successful deduction and retry. Capture evidence of the last-unit race separately. |
| Reporting and handover, Sprint 2 | All three, coordinated by project lead | Agree BR6. Demonstrate US07, reconcile the table in section 6 and repeat installation on another machine. |
| Evaluation throughout | Each team member | Link story, design decision, actual change, review feedback and test result. Keep individual reflections and peer assessments private. |

**Planning trade-off.** The shared deadline constrains scope. Estimate work against actual availability and Azure access before committing optional stories. Keep a local demonstration available. If time is tight, defer extensions before cutting the refusal, retry and reconciliation checks. Record the cost assumption for any hosted service in the project plan.

**MSc evaluation question.** Can two counters both see the last unit without both selling it? Walk through two requests that each read a quantity of one. Compare an early availability check alone with a second check at the point of deduction. Record final quantity, number of completions and what the unsuccessful user sees. Discuss the additional complexity of reservations, including abandoned requests. The prototype proposes no reservations. Evidence should come from actual runs.

Use the [existing sprint plan](System-Analysis-and-Sprint-Plan.md) for the proposed two-week cadence and [testing strategy](Testing-Strategy.md) for browser and API coverage. During refinement, treat US02 AC4 and the direct confirmation check in US01 AC3 as cross-sprint checks dependent on US05. Track them explicitly until verified.

## 9. Decisions for the first review

| Priority | Question and proposed owner | What changes if the assumption is wrong |
| --- | --- | --- |
| Before committing scope | Project lead to confirm the current case, rubric, required models, technology restrictions and submission rules with the lecturer. | Reconcile R01–R06, backlog, hosting and deliverables against the current brief. |
| Before ERD approval | Chamara to establish whether a prescription already exists, whether repeat or partial fulfilment is allowed and when a purchase is final. | Separate prescription and fulfilment records, revise US05 and US07 and agree stock reversal rules. |
| Before customer wireframes | Frontend lead to confirm who enters requests, what constitutes a customer match, who sees history and what happens when ID is unavailable. | Revise permissions, labels, verification events and US01, US02 and US04. |
| Before inventory design | Chamara to confirm threshold scope, expiry-day treatment, batch selection and whether the warning must be a pop-up. | Revise BR3 and BR5, inventory totals and US03, US05 and US06. |
| Before sprint commitments | Project lead to ask whether registration, record editing, receipts, multiple items or additional fraud controls are essential. | Promote relevant US08–US11 items and revise estimates alongside the team. |
| Before report acceptance | Project lead and manager representative to confirm date basis, statuses, store visibility and the meaning of stock item. | Revise BR6 and the expected report sets if reporting uses issue dates, individual batches or all attempts. |

For each answer, record the date, source or meeting, decision, owner, affected IDs and revised example. Review a successful and a refused journey with all three team members before treating this draft as agreed scope.
