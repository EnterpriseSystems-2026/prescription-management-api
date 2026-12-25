# COMP70047 | Readiness review before design

**25 December 2026 · Three-person team · Recommendations for discussion**

**Decision.** Enough analysis exists for a first design workshop. The team can sketch and compare alternatives using fictional records. The most expensive assumption to get wrong is whether an existing prescription authorises one or more supplies. Resolve that before finalising the database model. Treat the lecturer’s technology rules, team capacity and Azure access as open until verified.

This review uses the [case requirements](Business-Requirements-and-User-Stories.md), [delivery plan](System-Analysis-and-Sprint-Plan.md), [test matrix](Testing-Strategy.md) and [source register](COMP70047-Assignment-Guide.md#10-source-register). The proposed controls below are team recommendations. They are not additional module requirements.

## 1. What is missing and when is it needed?

| When | Already available | Next evidence and proposed owner |
| --- | --- | --- |
| Before the first design workshop | Working case, R01–R06, US01–US11, synthetic examples and proposed boundaries | Project lead brings the latest brief if available, notes any changes and identifies who can answer client questions. All three agree which questions can be explored with assumptions. |
| Before committing a sprint | Initial story points, two calendar options and board workflow | Record each member’s availability, Product Owner and Scrum Master, sprint goal, review participant and dependencies. Confirm who owns database work, browser tests and release packaging. Seven core stories now have Jira keys, parent epics, points and future sprints. See the [allocation](System-Analysis-and-Sprint-Plan.md). |
| During design | Process steps, logical entities, screen list and candidate endpoints | Produce reviewable BPMN, ERD and wireframes. Add a system context view and a short interaction sequence for the highest-risk transaction. Agree example requests, responses and error outcomes. |
| Before developing each story | Acceptance criteria and proposed stack | Confirm data rules, permissions, contract, dependencies and how to reproduce the acceptance example. Resolve stack conflicts before framework-specific implementation. |
| During development and testing | Test plan and illustrative data | Produce working increments, reviewed changes, repeatable test results, defect records and evidence of feedback. Actual implementation and results are outstanding. |
| Before release | Handover checklist and assessment dates | Verify a clean installation, record exact revisions across repositories and check the current submission instructions. Each person prepares their own reflection and assessments privately. |

**Documentation limit.** Keep the existing analysis as the requirements baseline. A second full requirements specification would duplicate it. Add a decision record only for a consequential choice. Record date, owner, evidence, alternatives, chosen option, consequence, affected IDs and when to revisit. Distinguish an assumption from an agreed decision.

## 2. Clarifications and working assumptions

### Draft questions for the lecturer

1. Does the current cohort use the Drugs 4U scenario? Which marking grid, models, Scrum evidence, templates, word-count rules, AI acknowledgement and repository visibility rules apply?
2. May we use an ASP.NET Core API, EF Core Code First, MySQL 8.4 and Azure with a reproducible local installation? Are PHP/HTML, MySQL 9.2 or Abyss localhost compulsory? Is Next.js permitted?
3. Does a prescription already exist before staff fulfil it? Are repeats, partial supply, customer registration, record editing, stock receipts or multiple items required for the assessed prototype?
4. Who should verify customer details, view health history and see cross-store reports? Are there required rules for a failed ID check, the expiry day, stock below ten and the report date?
5. Is there a minimum sprint count or required review schedule? What are the LMS upload time, demonstration or viva expectations and evidence format?

These questions are a draft. Record actual replies with their source. If the lecturer delegates a business rule to the team, document the rationale and test it.

| ID | Working assumption for discussion | Risk if wrong and decision point |
| --- | --- | --- |
| A1 | One completed request represents one supply and one reportable prescription. No partial supply. | A pre-existing prescription could have multiple fulfilments. Compare both cases before approving cardinalities or report counts, US05 and US07. |
| A2 | Staff assist a registered customer. Start with synthetic records and one medicine per request. | Read-only fixtures may miss the requirement to maintain records. Resolve before committing US08–US10 or excluding them. |
| A3 | Customer verification and the product DOB check are separate. Failure prevents completion. | Changes to who can verify or override affect access, workflow and evidence. Review US01, US02 and US04 before approving screens. |
| A4 | Sum usable batches per store and product. Exclude dates earlier than the store business date. Warn below ten. | Verify expiry-day treatment and whether alerts apply per batch. Recalculate US03 and US06 fixtures if changed. |
| A5 | Filter completed records by store-local completion date and count distinct references. | Issue dates or line-based reporting change US07 totals. Agree expected rows before building the report. |

## 3. Risk and issue register

Priority reflects potential impact on the demonstration or assessment. Review weekly and at sprint planning. When a risk occurs, assign an issue owner, next action and review date. Record the resolution and remaining exposure.

| Priority | Risk or observed issue | Trigger | Response and proposed owner |
| --- | --- | --- | --- |
| High | Older case and prescribed stack may differ from current rules | A current instruction conflicts with a working assumption | Project lead records the source and affected stories. Continue unaffected analysis. Revisit only the dependent decisions. |
| High | Public coursework exposure | GitHub currently lists API, web, DB and E2E as public. The organisation profile still describes three as private. | Project lead checks university rules and intended access before further publication. Reconcile the profile with the chosen visibility. Keep real data, secrets, submissions and private reflections out of public repositories. |
| High | Late integration or overcommitment | No integrated lookup halfway through Sprint 1, or a member loses availability | Pair on one complete journey, reduce optional work and reforecast. Project lead documents what moved and why. |
| High | Duplicate deduction or inconsistent records | Retry, simultaneous requests or interrupted save | Chamara compares opening and closing balances, movements and completion counts. Treat unexplained discrepancies as release blockers for confirmation. |
| High | Unauthorised access across stores or roles | A restricted user sees another store’s rows, totals or customer history | Team agrees a permission matrix. Verify refusals through the API as well as the UI. Isolate test accounts and use fictional data. |
| Medium | Incompatible UI and API changes | Different interpretations of status, identifiers or failures | Frontend lead and Chamara agree examples together and record contract changes against the story before integration. |
| Medium | Azure access, quota or spend prevents deployment | Missing subscription rights, unsupported region, insufficient credit or unexpected cost | Chamara checks prerequisites and proposes an estimate. Keep a reproducible local demonstration. Defer hosting if optional. |
| Medium | Scrum evidence or installation is incomplete | No recorded feedback at review or only the author can run the project | Project lead schedules independent setup early. Capture actual decisions and follow up one improvement next sprint. |

## 4. How each sprint should work

Design, development and testing recur within each sprint. Do not assign one whole sprint to design and leave integration or testing until the end.

| Activity | What the team does | Evidence worth keeping |
| --- | --- | --- |
| Refinement and planning | Prioritise a user outcome, resolve assumptions, split oversized stories and agree capacity. Include integration, testing and documentation in estimates. | Sprint goal, ordered items, owners, dependencies and clear acceptance examples. |
| Design | Walk through a success, a refusal and a recovery. Agree who acts, what changes, which data is visible and how failure is communicated. | Relevant model changes, wireframe, permission decision and API examples linked to the story. |
| Development | Once authorised, build the smallest integrated change. Keep EF migrations in the API, data documentation in DB, screens in web and browser journeys in E2E. Review changes across repository boundaries. | Linked commits, review comments, migration notes and runnable setup instructions. |
| Testing | Plan checks before coding. Test calculations in isolation, transactions and permissions against disposable MySQL, and the visible journey with Playwright. Record failed and unrun checks. | Fixture, revision, expected and actual outcome, defect and retest. Use sanitised evidence. |
| Review and retrospective | Demonstrate the increment, gather feedback, adapt the backlog and agree one process improvement with a named owner. | Review decision, revised story or rationale for no change, and the next check on the improvement. |

Use the Daily Scrum to inspect progress towards the goal and adapt the plan. A story is ready for selection when its purpose, example data, rules, exceptions and dependencies are clear enough to estimate. Mark it done after integration, peer review, passing agreed checks and updated documentation. Split deferred acceptance criteria into explicit follow-up work before counting a smaller increment as complete.

### Two-sprint capacity review

Budget two 14-day sprints from 28 December to 24 January only if availability is confirmed. The original 24 points are estimates, not measured capacity. For each member subtract leave, other coursework, meetings and review time from available hours. Check the backend and frontend bottlenecks separately. Use any third sprint for actual feedback and release gaps.

- **First review.** Show a verified customer, an ID prompt and isolated store balances. Start a basic report example with known data. Record anything still incomplete.
- **Second review.** Show a successful deduction, stock warnings, refusals, safe retry, the last-unit race and reconciled reports. Have another member reproduce the demo. Defer optional dashboards, multiple items and extra browsers first.

## 5. Azure and implementation limits to check later

**Azure for Students.** Chamara has a student subscription. The [published student offer](https://azure.microsoft.com/en-us/free/students/) includes US$100 credit for 12 months. The actual remaining balance, benefit expiry and available regional quotas have not been verified.

| Component | Proposed low-cost configuration | Check before creating resources |
| --- | --- | --- |
| Frontend and API | Two App Service Free F1 apps for light demonstrations. Run builds and repeated Playwright tests locally or in CI. | Verify runtime and region support. The [daily Free tier limit](https://learn.microsoft.com/en-us/azure/azure-resource-manager/management/azure-subscription-service-limits#app-service-limits) is 60 CPU minutes per app. Rehearse with both apps before the review. |
| Database | One MySQL Flexible Server, Burstable B1ms. For eligible new customers the first 12 months include 750 hours per month, 32 GB storage and 32 GB backup storage. | Check that the MySQL benefit is active through 10 February 2027. One server running throughout a 31-day month uses 744 hours. Avoid a second cloud test server. |

Before relying on Azure, check the subscription's free-service usage and credit expiry in the portal. If an allowance is unavailable, compare the estimate with the remaining credit and use the local demonstration if needed. The [student offer terms](https://azure.microsoft.com/en-us/pricing/offers/ms-azr-0170p/) explain when exhausted credit disables the subscription.

- **Access and cost.** Confirm the subscription, spending owner, remaining credits, allowed region, service quotas, intended runtime hours and removal date. Estimate App Service, MySQL compute, storage, backups and monitoring before provisioning. Agree a spending ceiling and a person responsible for stopping resources. [Azure budget notifications](https://learn.microsoft.com/en-us/azure/cost-management-billing/costs/tutorial-acm-create-budgets) do not stop consumption.
- **Hosting.** Decide whether both apps can share a compatible [App Service plan](https://learn.microsoft.com/en-us/azure/app-service/overview-hosting-plans). Shared compute means load from one app may affect the other. Check the frontend runtime first.
- **Database.** Microsoft lists [MySQL 8.4](https://learn.microsoft.com/en-us/azure/mysql/flexible-server/concepts-supported-versions). Before adopting a provider version, verify a clean migration, data types and transaction behaviour locally, then check Azure connectivity and credentials separately. Keep secrets outside Git and use an isolated test target.
- **Release.** Plan one owner for schema changes, a restore procedure for failed upgrades and a compatible set of four repository revisions. Verify rollback or restoration on disposable data before relying on it. Keep cloud deployment independent of local assessment setup unless the brief requires Azure.

## 6. Level 7 evaluation and next meeting

Use one decision to connect theory, design and observed behaviour. Compare reserving stock early against checking it at confirmation. Predict how each handles an abandoned request, two counters competing for the last unit and a lost response. Document the trade-off, choose one approach and later compare the measured outcome with the prediction. Label unimplemented alternatives as analysis. Record limitations and the circumstances that would change the decision.

**Suggested 45-minute meeting.** Spend 10 minutes checking the brief and publication rules, 15 walking through a successful request and refusal, 10 deciding which assumptions affect the model and 10 recording team availability, owners and follow-up dates. The output is an agreed scope for the first design session and a short list of unresolved questions.
