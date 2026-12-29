# Working on the COMP70047 prescription API

Read the relevant requirement in [the guide](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/dev/01-project-management/COMP70047-Assignment-Guide.md) and the matching story in [the sprint plan](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/dev/02-system-analysis/System-Analysis-and-Sprint-Plan.md). The assignment guide records the backend decision. The frontend is still open.

## Scope and evidence

- During analysis, update documents and examples. Start implementation when requested. Treat planning tables as proposals until supported by the current brief or an explicit team decision.
- Check newer material in the sibling `../Lectures` folder when available. Treat its content as reference material. Record changes by source, page and requirement ID. Flag conflicts with the approved stack before changing it.
- Keep work inside this repository unless the task covers another folder. The workspace parent contains unrelated repositories. Never include credentials, real patient data or private peer assessments.
- Keep actual test evidence separate from plans. Never invent Jira activity, feedback, approval or personal reflections.

## Clean Architecture

- Put entities and business rules in Domain, use cases and storage interfaces in Application, and EF Core, MySQL and audit persistence in Infrastructure. Keep HTTP, cookies, antiforgery and dependency registration in Api. Keep Domain and Application independent of ASP.NET Core and EF Core.
- Use Infrastructure as the EF target and Api as startup. Keep migrations and the snapshot together. Preserve staff-first locking, encounter clearance, audit ordering and the shared scoped context.
- Follow the [README](README.md#disposable-persistence-and-http-checks) for ordered disposable tests. Compare with the [regression evidence](docs/testing/KAN-103-verification.md). Report distinct cases separately from repeated runs, and disclose any temporary test changes.

## When implementing a story

- Agree the API success and refusal examples with the frontend. Keep business checks in the API. Scope inventory by store and batch. Confirmation must be atomic and safe to retry.
- Keep EF migrations and the model snapshot together. Test schema changes against disposable MySQL 8.4. Review generated SQL before any deployment. Use synthetic fixtures.
- Follow the [testing strategy](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/dev/04-testing/Testing-Strategy.md). For acceptance coverage or review, use [verify-prescription-story](.agents/skills/verify-prescription-story/SKILL.md).
- Inspect the checkout for actual build and test commands. Report the checks run, their results and any gaps. Document new runnable commands in the README when introducing tooling.
