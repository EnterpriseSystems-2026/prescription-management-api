# prescription-management-api
COMP70047 Enterprise Systems | Prescription Management System prototype | ASP.NET Core Web API

**KAN-86 · Backend foundation** — A .NET 10 API host with xUnit HTTP tests. Only the host readiness check is implemented. No staff sessions, business endpoints, database access or migrations are included.

## Run locally

Use the repository root and .NET SDK 10.0.405. Check `dotnet --version` here. On Windows use `Get-Command dotnet` to check the executable if another installation takes precedence. The SDK pin is exact.

```powershell
dotnet dev-certs https --check --trust
dotnet tool restore
dotnet tool run dotnet-ef --version
dotnet restore --locked-mode
dotnet build -c Release --no-restore -warnaserror
dotnet test -c Release --no-build --list-tests
dotnet test -c Release --no-build
dotnet run --project src/PrescriptionManagement.Api -c Release --no-build --launch-profile Development
```

If the development certificate is missing or untrusted, run `dotnet dev-certs https --trust` on your own workstation and repeat the check. Use a second terminal while the host runs.

```powershell
Invoke-RestMethod https://localhost:7100/health/ready
Invoke-RestMethod https://localhost:7100/openapi/v1.json
```

| Request | Expected response |
|---|---|
| GET /health/ready | 200 and only `{"status":"ready"}`, with caching disabled. This checks the host only. |
| GET /openapi/v1.json | 200 in Development, 404 outside Development. Only implemented routes appear. |
| POST /health/ready | 405 with problem details and a correlation ID |
| GET /missing | 404 with problem details and a correlation ID |

Stop the host with **Ctrl+C**. If port 7100 is busy, identify the listener before stopping anything. To use an available port, append `-- --urls https://localhost:7101` to the run command and adjust both requests. If restore fails, check the SDK and NuGet connectivity before changing the committed lock files.

## Configuration and scope

- The Development launch profile binds to HTTPS on localhost. The checked-in settings contain logging levels and loopback host names. No database, cloud account, credentials or seed data are needed. Never disable TLS verification to make a check pass.
- The API project has a UserSecretsId for future developer-specific settings. Use ASP.NET Core user secrets locally and a protected deployment configuration for hosted environments. Do not commit secrets or log connection strings. Never use the migration or administrator login as the application identity.
- [KAN-37](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/main/03-system-design/contracts/README.md) reserves `/api/v1` for business operations. The unversioned readiness route is operational. The generated document and framework routing errors do not implement the planned business contract or its domain error codes. Authentication belongs to KAN-43.
- [KAN-89](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/main/05-development-readiness/KAN-89-EF-MySQL.md) verified the provider independently. The API pins EF Core, Relational, Design and local dotnet-ef 10.0.16, Oracle MySql.EntityFrameworkCore 10.0.12 and MySql.Data 26.10.0. Keep the future Code First history in this repository. Do not import the test model.
- The xUnit suite uses an in-memory HTTP host. Use the live requests above to check the development certificate and Kestrel separately. Local MySQL 8.4 is planned for later persistence work. Azure deployment remains deferred.

## Project references

[Complete project documentation and diagrams](https://github.com/EnterpriseSystems-2026/prescription-management-docs/tree/dev)

- [Assignment guide and technology decisions](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/dev/01-project-management/COMP70047-Assignment-Guide.md)
- [Pre-design review, risks and clarification questions](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/dev/02-system-analysis/Pre-Design-Review.md)
- [Business requirements, process analysis and detailed user stories](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/dev/02-system-analysis/Business-Requirements-and-User-Stories.md)
- [System analysis, user stories and sprints](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/dev/02-system-analysis/System-Analysis-and-Sprint-Plan.md)
- [Testing plan including Playwright](https://github.com/EnterpriseSystems-2026/prescription-management-docs/blob/dev/04-testing/Testing-Strategy.md)
- [Codex repository instructions](AGENTS.md) and [story verification skill](.agents/skills/verify-prescription-story/SKILL.md)
