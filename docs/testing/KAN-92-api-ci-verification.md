# KAN-92 · API PR CI verification

[Story](https://enterprisesystems-2026.atlassian.net/browse/KAN-92) · [Workflow](../../.github/workflows/ci.yml) · [Disposable runner](../../scripts/ci/run-disposable-mysql-checks.sh) · base `483940b`

## Scope

This covers the **API repository slice** of `KAN-92` only:

- Triggered on `pull_request` to `dev` and `main`, plus `workflow_dispatch`, with `permissions: contents: read`.
- No deployment steps, no Azure resources, and no branch-protection or approval-rule changes.
- Full `KAN-92` completion remains open until `KAN-91` and the database, web, and E2E repositories are wired into cross-repository checks and an intentionally failing check is recorded.

## Jobs and safeguards

1. **Build, EF drift, and unit tests (`build-and-unit-tests`)**
   - Installs exact `.NET SDK 10.0.405` from `global.json` and restores local `dotnet-ef 10.0.16`.
   - Runs `dotnet restore --locked-mode`, `dotnet build -c Release --no-restore -warnaserror`, `dotnet tool run dotnet-ef migrations has-pending-model-changes`, and `dotnet test -c Release --no-build` (30 fast tests).
2. **Disposable MySQL 8.4 ordered integration checks (`disposable-mysql-integration`)**
   - Starts an ephemeral `mysql:8.4` container on `127.0.0.1:13306` with `TLSv1.3` (`VerifyCA`) and `log-bin-trust-function-creators=1`.
   - Generates random per-run passwords and a 32-hex ownership marker, masking all generated secrets via `::add-mask::`.
   - Provisions fresh schemas `pmsit<run>a` and `pmsit<run>b` with separate least-privilege temporary accounts (`m`, `r`, `r_audit`) and runs all 22 ordered regression checks from the [README](../../README.md#disposable-persistence-and-http-checks) on each schema.
   - Verifies server UUID and account ownership marker in an `EXIT` trap, drops only owned schemas and accounts, checks `remaining_dbs=0, remaining_users=0`, and removes the container and temp directory.

## Verified 31 December 2026

- **PR:** [#49](https://github.com/EnterpriseSystems-2026/prescription-management-api/pull/49) (`feature/KAN-92-api-pr-ci` → `dev`, commit `65ea449`)
- **GitHub Actions run (`feature → dev`):** [#52969359452](https://github.com/EnterpriseSystems-2026/prescription-management-api/actions/runs/52969359452)
  - `Build, EF drift, and unit tests` (job `164001241663`): **Passed** in 34s (SDK `10.0.405`, `dotnet-ef 10.0.16`, 0 warnings, 0 EF drift, 30 fast tests passed).
  - `Disposable MySQL 8.4 ordered integration checks` (job `164001530938`): **Passed** in 3m48s (all 22 ordered checks passed on schema `a` and all 22 passed on schema `b`; `Cleanup verification: remaining_dbs=0, remaining_users=0`).
- **PR (`dev → main`):** [#50](https://github.com/EnterpriseSystems-2026/prescription-management-api/pull/50) (`b569c76` → `b774f02`), passing run [#52970127936](https://github.com/EnterpriseSystems-2026/prescription-management-api/actions/runs/52970127936).
- **Intentionally failing PR check (`feature → dev`):** [#51](https://github.com/EnterpriseSystems-2026/prescription-management-api/pull/51) (`feature/KAN-92-openapi-logout-metadata`), commit `053ccf0` added OpenAPI regression coverage for all 18 `/api/v1` operations and `POST /api/v1/session/logout` declaring `204 No Content`.
  - Failing run [#52972718935](https://github.com/EnterpriseSystems-2026/prescription-management-api/actions/runs/52972718935): `Build, EF drift, and unit tests` (job `164012362764`) **Failed** in 38s on `DevelopmentDocumentDescribesReadinessAndSessionsAsync` (`Logout OpenAPI metadata must declare 204 No Content.`); `Disposable MySQL 8.4 ordered integration checks` (job `164012717103`) was automatically skipped.
  - Resolved in the follow-up commit adding `.Produces(204)` to `/api/v1/session/logout` in `SessionEndpoints.cs`.
- **Local check:** Locked restore, warning-free Release build, EF no drift, and 30 fast tests passed on Windows before push.
- **Note:** GitHub Actions emitted a Node.js 20 deprecation notice for `actions/checkout@v4` and `actions/setup-dotnet@v4` (automatically executed on Node.js 24).
