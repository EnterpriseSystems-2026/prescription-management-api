using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using PrescriptionManagement.Api.Authentication;
using PrescriptionManagement.Api.Persistence;
using static PrescriptionManagement.Api.Tests.SessionPersistenceTests;

namespace PrescriptionManagement.Api.Tests;

public sealed class WorkspaceTests
{
    [Fact]
    public void EncounterMustBelongToThisSessionVersionAndRequest()
    {
        var counter = new Workspace("session", "S004", 2, "counter", ["B"]);
        var match = new Encounter("session", 2, "B", "request", "C001", 1);
        var target = new AccessTarget(["B"], "B", "request", "C001", 1, match);
        Assert.NotNull(counter.Scope(Operation.MedicationHistory, target));
        foreach (var bad in new[] { target with { Match = null }, target with { Revision = 2 },
            target with { CustomerId = "C002" }, target with { RequestId = "other" },
            target with { OwnerStore = "A" }, target with { Match = match with { SessionId = "other" } } })
            Assert.Null(counter.Scope(Operation.Customer, bad));
        Assert.Null((counter with { Version = 3 }).Scope(Operation.MedicationHistory, target));
        Assert.Null(counter.Scope(Operation.ManagePrescription, target with { OwnerStore = "A" }));
        Assert.Null(counter.Scope(Operation.Availability, target with { OwnerStore = "A" }));
        Assert.Null(counter.Scope(Operation.Unclassified, target));
    }

    [Theory]
    [InlineData("counter", true, false, false, false)]
    [InlineData("inventory", false, true, false, false)]
    [InlineData("manager", false, true, true, false)]
    [InlineData("administrator", false, true, true, true)]
    public void RoleMatrix(string role, bool counter, bool inventory, bool reports, bool audit)
    {
        var workspace = new Workspace("s", "actor", 2, role, audit ? [] : ["A"]);
        var target = new AccessTarget(["A"], "A", "R");
        Assert.NotNull(workspace.Scope(Operation.Availability, target));
        Assert.Equal(counter, workspace.Scope(Operation.OpenPrescription, target) != null);
        Assert.Equal(counter, workspace.Scope(Operation.ManagePrescription, target) != null);
        Assert.Equal(inventory, workspace.Scope(Operation.Inventory, target) != null);
        Assert.Equal(reports, workspace.Scope(Operation.PrescriptionReport, target) != null);
        Assert.Equal(audit, workspace.Scope(Operation.Audit, new([])) != null);
        Assert.Equal(audit, workspace.Scope(Operation.Inventory, new(["B"])) != null);
        Assert.Null(workspace.Scope(Operation.Customer, target));
    }

    private sealed class Outage : SaveChangesInterceptor
    {
        public bool Fail;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken token = default)
        {
            if (Fail && data.Context!.ChangeTracker.Entries<AuditEvent>().Any())
                throw new DbUpdateException("Synthetic audit outage");
            return ValueTask.FromResult(result);
        }
    }

    [DisposableMySqlFact]
    public async Task WorkspaceHttpRoundTrip()
    {
        await using var seed = Open("m");
        await using var runtime = Open("r");
        var connection = new MySqlConnectionStringBuilder(runtime.Database.GetDbConnection().ConnectionString)
        {
            Password = Environment.GetEnvironmentVariable("PMS_TEST_RUNTIME")
        };
        var start = DateTime.UtcNow.Date.AddDays(-1);
        var password = Guid.NewGuid().ToString("N");
        var maintenance = new GrantMaintenance(seed);
        foreach (var id in new[] { "S004", "S005", "S006", "S009", "S011", "S003", "Empty47" })
        {
            var identity = "workspace:" + id;
            var account = new StaffAccount
            {
                IdentityRef = identity,
                NormalizedUserName = id.ToUpperInvariant(),
                Enabled = true,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                PasswordHash = ""
            };
            account.PasswordHash = new PasswordHasher<StaffAccount>().HashPassword(account, password);
            seed.AddRange(account, new Staff { StaffId = id, IdentityRef = identity, DisplayName = "Test " + id });
        }
        await seed.SaveChangesAsync();
        seed.ChangeTracker.Clear();
        foreach (var grant in new GrantPeriod[]
        {
            new("C4","S004","counter","B",start,null),
            new("I5","S005","inventory","B",start,null),
            new("MA","S006","manager","A",start,null),
            new("MB","S006","manager","B",start,null),
            new("M3","S003","manager","A",start,null),
            new("ORG","S009","administrator",null,start,null),
            new("IA","S011","inventory","A",start,null),
            new("IB","S011","inventory","B",start,null)
        }) Assert.True(await maintenance.AddAsync(grant));

        const string origin = "https://localhost:7100";
        const string session = "/api/v1/session";
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Sessions:Origin"] = origin;
        builder.Configuration["ConnectionStrings:Pms"] = connection.ConnectionString;
        builder.AddStaffSessions();
        var outage = new Outage();
        builder.Services.AddDbContext<PrescriptionContext>(o => o.AddInterceptors(outage));
        await using var app = builder.Build();
        app.Use(SessionEndpoints.Guard);
        app.MapStaffSessions();

        // These routes exist only in TestServer. No production business endpoint is added.
        void Probe(string path, Operation operation, AccessTarget target) =>
            app.MapGet("/api/v1/" + path, (HttpContext http) =>
                Results.Ok(http.Features.Get<AuthorisedScope>()!.Stores))
                .WithMetadata(new WorkspacePolicy(operation, _ => Task.FromResult(target)));
        Probe("batchB", Operation.Inventory, new(["B"]));
        Probe("history", Operation.MedicationHistory, new(["B"], "B", "R", "C001", 1));
        Probe("both", Operation.PrescriptionReport, new(["A", "B"]));
        Probe("selected", Operation.PrescriptionReport, new([]));
        Probe("audit", Operation.Audit, new([]));
        Probe("supply", Operation.ManagePrescription, new(["B"], "B", "R"));
        Probe("other", Operation.ManagePrescription, new(["B"], "A", "R"));
        await app.StartAsync();
        using var client = new HttpClient(new CookieContainerHandler { InnerHandler = app.GetTestServer().CreateHandler() })
        { BaseAddress = new Uri(origin) };
        client.DefaultRequestHeaders.Add("Origin", origin);
        async Task Proof()
        {
            var csrf = await client.GetFromJsonAsync<JsonElement>(session + "/csrf");
            client.DefaultRequestHeaders.Remove("X-CSRF-Token");
            client.DefaultRequestHeaders.Add("X-CSRF-Token", csrf.GetProperty("token").GetString());
        }
        void Version(int version)
        {
            client.DefaultRequestHeaders.Remove("X-Context-Version");
            client.DefaultRequestHeaders.Add("X-Context-Version", version.ToString());
        }
        async Task Login(string username)
        {
            await Proof();
            var login = await client.PostAsJsonAsync(session, new { username, password });
            Assert.Equal(200, (int)login.StatusCode);
            await Proof();
            Version(1);
        }
        async Task Refused(HttpResponseMessage response, int status, string code = "accessDenied")
        {
            Assert.Equal(status, (int)response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(code, body.GetProperty("code").GetString());
            Assert.Equal(5, body.EnumerateObject().Count());
            Assert.False(response.Headers.Contains("Set-Cookie"));
        }
        Task<HttpResponseMessage> Select(params string[] grantIds) =>
            client.PutAsJsonAsync(session + "/workspace", new { grantIds });
        Task<HttpResponseMessage> Get(string path) => client.GetAsync("/api/v1/" + path);
        string? previousCookie = null;
        async Task Choose(int version, params string[] ids)
        {
            var response = await Select(ids);
            Assert.Equal(200, (int)response.StatusCode);
            Assert.Contains(response.Headers.GetValues("Set-Cookie"), x => x.StartsWith("__Host-pms="));
            previousCookie = response.Headers.GetValues("Set-Cookie").Single(x => x.StartsWith("__Host-pms=")).Split(';')[0];
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(version, body.GetProperty("contextVersion").GetInt32());
            Assert.Equal(ids, body.GetProperty("active").Deserialize<string[]>());
            var read = await client.GetFromJsonAsync<JsonElement>(session);
            Assert.Equal(ids, read.GetProperty("active").Deserialize<string[]>());
            Version(version);
        }

        await Login("Empty47");
        await Refused(await Select("C4"), 403);
        await Login("S004");
        await Refused(await Get("supply"), 403);
        await Refused(await Select("C4", "C4"), 422, "invalidInput");
        await Refused(await Select("ORG"), 403);
        await Refused(await client.PutAsJsonAsync(session + "/workspace", new { grantIds = new[] { "C4" }, role = "administrator" }), 400, "invalidRequest");
        Version(0);
        await Refused(await Select("C4"), 400, "invalidRequest");
        Version(1);
        await Choose(2, "C4");
        await Refused(await Select("C4"), 403);
        Assert.Equal(200, (int)(await Get("supply")).StatusCode);
        await Refused(await Get("other"), 403);
        await Refused(await Get("history"), 403);
        await Refused(await Get("batchB"), 403);
        await Login("S005");
        await Choose(2, "I5");
        Assert.Equal(200, (int)(await Get("batchB")).StatusCode);
        await Refused(await Get("history"), 403);
        // W2 override is isolated from the baseline S005 assertions above.
        Assert.True(await maintenance.AddAsync(new("C5", "S005", "counter", "A", start, null)));
        Assert.True(await maintenance.AddAsync(new("IA5", "S005", "inventory", "A", start, null)));
        await Proof();
        await Refused(await Select("I5", "C5"), 403);
        await Choose(3, "C5");
        await Refused(await Get("batchB"), 403);
        using var replay = app.GetTestClient();
        replay.BaseAddress = new Uri(origin);
        replay.DefaultRequestHeaders.Add("Cookie", previousCookie);
        await Proof();
        await Choose(4, "I5");
        await Refused(await replay.GetAsync(session), 401, "unauthenticated");
        await Refused(await Get("supply"), 403);
        Assert.True(await maintenance.EndAsync("S005", "C5", DateTime.UtcNow.Date));
        Assert.True(await maintenance.EndAsync("S005", "IA5", DateTime.UtcNow.Date));
        await Login("S011");
        await Refused(await Select("IA", "IB"), 403);
        await Choose(2, "IA");
        await Refused(await Get("batchB"), 403);
        await Proof();
        await Choose(3, "IB");
        await Proof();
        Version(2);
        await Refused(await Get("batchB"), 409, "staleContext");
        await Refused(await Select("IA"), 409, "staleContext");
        Version(3);
        Assert.Equal(200, (int)(await Get("batchB")).StatusCode);
        await Login("S003");
        await Choose(2, "M3");
        await Refused(await Get("both"), 403);
        await Login("S006");
        await Choose(2, "MA");
        await Refused(await Get("both"), 403);
        Assert.Equal(new[] { "A" }, await client.GetFromJsonAsync<string[]>("/api/v1/selected"));
        await Proof();
        outage.Fail = true;
        await Refused(await Select("MA", "MB"), 503, "auditUnavailable");
        await Refused(await Get("selected"), 503, "auditUnavailable");
        outage.Fail = false;
        await Choose(3, "MA", "MB");
        Assert.Equal(200, (int)(await Get("both")).StatusCode);
        Assert.True(await maintenance.EndAsync("S006", "MB", DateTime.UtcNow.Date));
        await Refused(await Get("both"), 403, "contextRevoked");
        var cleared = await client.GetFromJsonAsync<JsonElement>(session);
        Assert.Empty(cleared.GetProperty("active").EnumerateArray());
        Assert.Equal(4, cleared.GetProperty("contextVersion").GetInt32());
        await Login("S009");
        await Choose(2, "ORG");
        Assert.Equal(200, (int)(await Get("audit")).StatusCode);
        Assert.Equal(200, (int)(await Get("both")).StatusCode);
        await Refused(await Get("supply"), 403);
        await Refused(await Get("history"), 403);
        await Proof();
        Assert.Equal(204, (int)(await client.PostAsync(session + "/logout", null)).StatusCode);
        Assert.True(await seed.Set<AuditEvent>().AnyAsync(x => x.ActorStaffId == "S005" &&
            x.Action == "MedicationHistory" && x.Outcome == "denied"));
        Assert.False(await seed.Set<StaffSession>().AnyAsync(x => x.RevokedAt == null));
    }
}
