using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using PrescriptionManagement.Api.Authentication;
using PrescriptionManagement.Application.Stock;
using static PrescriptionManagement.Api.Tests.SessionPersistenceTests;

namespace PrescriptionManagement.Api.Tests;

public sealed partial class VerificationApiTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2027, 1, 15, 9, 12, 43, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Probe : SaveChangesInterceptor
    {
        public string? Fail;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken token = default)
        {
            var reason = data.Context!.ChangeTracker.Entries<AuditEvent>().SingleOrDefault()?.Entity.Reason;
            if (reason != null && reason == Fail) throw new DbUpdateException("Synthetic audit outage");
            return ValueTask.FromResult(result);
        }
    }

    private sealed class NullStore : ICustomerStore, ISupplyStore
    {
        public Task<SupplyResult> Supply(Workspace workspace, string assignment, string requestId, int revision,
            CancellationToken token, bool recoveryOnly = false) => throw new InvalidOperationException();
        public ValueTask<SessionEncounter?> Encounter(string sessionId) => throw new InvalidOperationException();
        public void Add(SessionEncounter slot) => throw new InvalidOperationException();
        public void Add(PrescriptionRequest request) => throw new InvalidOperationException();
        public void Add(Verification evidence) => throw new InvalidOperationException();
        public Task<string> StoreZone(string storeId) => throw new InvalidOperationException();
        public Task<Customer?> CustomerAtLock(string id) => throw new InvalidOperationException();
        public Task<PrescriptionRequest?> RequestAtLock(string id) => throw new InvalidOperationException();
        public Task<RequestLockResult> RequestForUpdate(string id, bool noWait, CancellationToken token) => throw new InvalidOperationException();
        public Task<RequestItem?> Line(string requestId, CancellationToken token) => throw new InvalidOperationException();
        public Task<Medicine?> MedicineAtLock(string medicineId, CancellationToken token) => throw new InvalidOperationException();
        public Task<string?> ProductOutcome(string requestId, int revision, CancellationToken token) => throw new InvalidOperationException();
        public Task InsertLine(string itemId, string requestId, string medicineId, int units, CancellationToken token) => throw new InvalidOperationException();
        public Task UpdateLine(string requestId, string medicineId, int units, CancellationToken token) => throw new InvalidOperationException();
        public Task<int> UpdateRequest(string requestId, int expectedRevision, int newRevision, string newState, DateTime updatedAt, CancellationToken token) => throw new InvalidOperationException();
        public Task<bool> HasMatch(string? eventId, string requestId, int revision, string assignment) => throw new InvalidOperationException();
        public Task<(string[] Allergies, string[] Conditions)> Profile(string customerId) => throw new InvalidOperationException();
        public Task<List<HistoryRow>> History(string customerId, CancellationToken token) => throw new InvalidOperationException();
    }

    private sealed class NullStock : IStockReader
    {
        public Task<StoreStock?> ReadAsync(string storeId, string medicineId) => throw new InvalidOperationException();
    }

    [Fact]
    public async Task VerificationFlowValidatesInputsBeforeDatabaseAccess()
    {
        var clock = new Clock();
        var flow = new CustomerFlow(new NullStore(), new NullStock(), clock, new CustomerWindow(clock), new NullStore());
        var ws = new Workspace("S1", "ST1", 2, "counter", ["A"]);

        Assert.Equal("invalidRequest", (await flow.EditLine(ws, "A1", new("bad id", 1, "M101", 1))).Reason);
        Assert.Equal("invalidInput", (await flow.EditLine(ws, "A1", new("R1", 0, "M101", 1))).Reason);
        Assert.Equal("invalidInput", (await flow.EditLine(ws, "A1", new("R1", 1, "", 1))).Reason);
        Assert.Equal("invalidQuantity", (await flow.EditLine(ws, "A1", new("R1", 1, "M101", 0))).Reason);

        Assert.Equal("invalidRequest", (await flow.RecordProductDecision(ws, "A1", new("bad id", 2, "pass"))).Reason);
        Assert.Equal("invalidInput", (await flow.RecordProductDecision(ws, "A1", new("R1", 0, "pass"))).Reason);
        Assert.Equal("invalidInput", (await flow.RecordProductDecision(ws, "A1", new("R1", 2, "override"))).Reason);

        Assert.Equal("invalidRequest", (await flow.GetStatus(ws, "A1", "bad id")).Reason);
        Assert.Equal("invalidRequest", (await flow.Cancel(ws, "A1", new("bad id", 1))).Reason);
        Assert.Equal("invalidInput", (await flow.Cancel(ws, "A1", new("R1", 0))).Reason);
    }

    [DisposableMySqlFact]
    public Task VerificationHttpRoundTrip() => RunHttpRoundTrip(false);

    private static async Task RunHttpRoundTrip(bool confirmation)
    {
        await using var seed = Open("m");
        await using var runtime = Open("r");
        var connection = new MySqlConnectionStringBuilder(runtime.Database.GetDbConnection().ConnectionString)
        {
            Password = Environment.GetEnvironmentVariable("PMS_TEST_RUNTIME")
        };
        var clock = new Clock();
        var password = Guid.NewGuid().ToString("N");
        foreach (var role in new[] { "counter", "inventory", "manager", "administrator" })
        {
            var id = "K51" + role;
            var account = await seed.Set<StaffAccount>().SingleAsync(x => x.IdentityRef == id);
            account.PasswordHash = new PasswordHasher<StaffAccount>().HashPassword(account, password);
            account.SecurityStamp = Guid.NewGuid().ToString("N");
            account.Enabled = true;
        }
        await seed.SaveChangesAsync();
        seed.ChangeTracker.Clear();

        var stockBefore = JsonSerializer.Serialize(seed.Set<StockBatch>().AsNoTracking().OrderBy(x => x.BatchId).ToArray());
        var completionsBefore = await seed.Set<Completion>().CountAsync();

        const string origin = "https://localhost:7100";
        const string session = "/api/v1/session";
        const string open = "/api/v1/prescriptions";
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Sessions:Origin"] = origin;
        builder.Configuration["ConnectionStrings:Pms"] = connection.ConnectionString;
        builder.Configuration["CustomerVerification:AttemptsPerMinute"] = "50";
        builder.AddStaffSessions();
        builder.Services.AddSingleton<TimeProvider>(clock);
        var probe = new Probe();
        builder.Services.AddDbContext<PrescriptionContext>(o => o.AddInterceptors(probe));
        await using var app = builder.Build();
        app.Use(SessionEndpoints.Guard);
        app.MapStaffSessions();
        await app.StartAsync();

        HttpClient MakeClient()
        {
            var c = new HttpClient(new CookieContainerHandler { InnerHandler = app.GetTestServer().CreateHandler() })
            { BaseAddress = new Uri(origin) };
            c.DefaultRequestHeaders.Add("Origin", origin);
            return c;
        }

        async Task Proof(HttpClient c)
        {
            var csrf = await c.GetFromJsonAsync<JsonElement>(session + "/csrf");
            c.DefaultRequestHeaders.Remove("X-CSRF-Token");
            c.DefaultRequestHeaders.Add("X-CSRF-Token", csrf.GetProperty("token").GetString());
        }

        void Version(HttpClient c, int version)
        {
            c.DefaultRequestHeaders.Remove("X-Context-Version");
            c.DefaultRequestHeaders.Add("X-Context-Version", version.ToString());
        }

        async Task<HttpClient> SignIn(string role, string grant)
        {
            var c = MakeClient();
            await Proof(c);
            (await c.PostAsJsonAsync(session, new { username = "K51" + role, password })).EnsureSuccessStatusCode();
            await Proof(c);
            Version(c, 1);
            (await c.PutAsJsonAsync(session + "/workspace", new { grantIds = new[] { grant } })).EnsureSuccessStatusCode();
            Version(c, 2);
            await Proof(c);
            return c;
        }

        async Task<string> OpenDraft(HttpClient c)
        {
            var res = await c.PostAsJsonAsync(open, new { customerId = "C001", name = "Alex Example", birthDate = "2000-01-15" });
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            var body = await res.Content.ReadFromJsonAsync<JsonElement>();
            return body.GetProperty("requestId").GetString()!;
        }

        Task<HttpResponseMessage> PatchJson(HttpClient c, string url, object payload) =>
            c.SendOperation(HttpMethod.Patch, url, payload);

        using var counter = await SignIn("counter", "K51counter");
        if (confirmation)
        {
            await CheckConfirmation(seed, counter, OpenDraft, SignIn, probe, clock);
            (await counter.PostAsync(session + "/logout", null)).EnsureSuccessStatusCode();
            Assert.False(await seed.Set<StaffSession>().AnyAsync(x => x.RevokedAt == null));
            Assert.False(await seed.Set<SessionEncounter>().AnyAsync(x => x.RequestId != null));
            return;
        }

        // ID01 + ID19: First select flagged M101 -> rev 2 pendingId / productDob, identical repeat is no-op.
        var req1 = await OpenDraft(counter);
        var resource = $"{open}/{req1}";
        var version = await counter.VersionFor(resource);
        Assert.Equal("0-draft", version);
        var delayed = Guid.NewGuid();
        var line = new { expectedRevision = 1, medicineId = "M101", units = 1 };
        Assert.Equal(HttpStatusCode.BadRequest, (await counter.PatchAsJsonAsync(resource, line)).StatusCode);
        var unknown = await counter.PostOperation(resource + "/reconcile",
            new { expectedRevision = 1, action = "inspect" }, delayed, version);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unknown.StatusCode);
        var fenced = await counter.PostOperation(resource + "/reconcile",
            new { expectedRevision = 1, action = "fence" }, delayed, version);
        Assert.Equal("aborted", (await fenced.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("operationStatus").GetString());
        Assert.Equal(HttpStatusCode.Conflict,
            (await counter.SendOperation(HttpMethod.Patch, resource, line, delayed, version)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await counter.SendOperation(HttpMethod.Patch, resource, line, Guid.NewGuid(), version)).StatusCode);
        Assert.False(seed.Set<RequestItem>().Any(x => x.RequestId == req1));
        var sel1 = await PatchJson(counter, $"{open}/{req1}", new { expectedRevision = 1, medicineId = "M101", units = 1 });
        Assert.Equal(HttpStatusCode.OK, sel1.StatusCode);
        Assert.Equal("no-store", sel1.Headers.CacheControl?.ToString());
        var j1 = await sel1.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((2, "pendingId", "productDob", "M101", 1), (
            j1.GetProperty("revision").GetInt32(),
            j1.GetProperty("state").GetString(),
            j1.GetProperty("next").GetString(),
            j1.GetProperty("line").GetProperty("medicineId").GetString(),
            j1.GetProperty("line").GetProperty("units").GetInt32()));
        Assert.Equal(JsonValueKind.Null, j1.GetProperty("receipt").ValueKind);

        var noop = await PatchJson(counter, $"{open}/{req1}", new { expectedRevision = 2, medicineId = "M101", units = 1 });
        Assert.Equal(HttpStatusCode.OK, noop.StatusCode);
        Assert.Equal(2, (await noop.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetInt32());

        var stale = await PatchJson(counter, $"{open}/{req1}", new { expectedRevision = 1, medicineId = "M101", units = 1 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("staleRevision", (await stale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        // ID09: Reject extra document field, unknown type, invalid quantity, invalid outcome.
        var extraField = await counter.PostOperation($"{open}/{req1}/verifications",
            new { expectedRevision = 2, type = "productDob", outcome = "pass", documentNumber = "AB123" });
        Assert.Equal(HttpStatusCode.BadRequest, extraField.StatusCode);
        var badOutcome = await counter.PostOperation($"{open}/{req1}/verifications",
            new { expectedRevision = 2, type = "productDob", outcome = "override" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badOutcome.StatusCode);
        var badUnits = await PatchJson(counter, $"{open}/{req1}", new { expectedRevision = 2, medicineId = "M101", units = 0 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badUnits.StatusCode);
        Assert.Equal("invalidQuantity", (await badUnits.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        // ID14: Audit outage rolls back product decision.
        var decisionId = Guid.NewGuid();
        version = await counter.VersionFor(resource);
        var decisionBody = new { expectedRevision = 2, type = "productDob", outcome = "pass" };
        probe.Fail = "productDob:pass";
        var auditFail = await counter.PostOperation(resource + "/verifications", decisionBody, decisionId, version);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, auditFail.StatusCode);
        probe.Fail = null;

        // The failed transaction leaves its durable reservation. No implicit replay or cancellation.
        Assert.Equal(HttpStatusCode.Conflict, (await counter.GetAsync(resource)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await counter.PostOperation(resource + "/verifications", decisionBody, decisionId, version)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await counter.PostOperation(resource + "/cancel", new { expectedRevision = 2 }, Guid.NewGuid(), version)).StatusCode);
        var abort = await counter.PostOperation(resource + "/reconcile",
            new { expectedRevision = 2, action = "fence" }, decisionId, version);
        Assert.Equal("aborted", (await abort.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("operationStatus").GetString());
        Assert.False(seed.Set<Verification>().Any(x => x.RequestId == req1 && x.CheckType == "productDob"));

        // ID03: Explicit pass -> ready / confirm, replay rejected, GET status returns pass.
        var passId = Guid.NewGuid();
        version = await counter.VersionFor(resource);
        var passRes = await counter.PostOperation(resource + "/verifications", decisionBody, passId, version);
        Assert.Equal(HttpStatusCode.OK, passRes.StatusCode);
        var jp = await passRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((2, "ready", "confirm"), (
            jp.GetProperty("revision").GetInt32(),
            jp.GetProperty("state").GetString(),
            jp.GetProperty("next").GetString()));
        foreach (var action in new[] { "inspect", "fence" })
        {
            var recovery = await counter.PostOperation(resource + "/reconcile",
                new { expectedRevision = 2, action }, passId, version);
            Assert.Equal("committed", (await recovery.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("operationStatus").GetString());
        }
        Assert.Equal(HttpStatusCode.Conflict,
            (await counter.PostOperation(resource + "/verifications", decisionBody, passId, version)).StatusCode);
        Assert.Equal(1, seed.Set<Verification>().Count(x => x.RequestId == req1 && x.CheckType == "productDob"));
        var replayPass = await counter.PostOperation($"{open}/{req1}/verifications",
            new { expectedRevision = 2, type = "productDob", outcome = "pass" });
        Assert.Equal(HttpStatusCode.Conflict, replayPass.StatusCode);
        var status1 = await counter.GetFromJsonAsync<JsonElement>($"{open}/{req1}");
        Assert.Equal((2, "ready", "pass"), (
            status1.GetProperty("revision").GetInt32(),
            status1.GetProperty("state").GetString(),
            status1.GetProperty("productOutcome").GetString()));

        // ID05 + ID06: Edit units 1 -> 2 advances to rev 3 draft / matchAgain and clears encounter.
        var editUnits = await PatchJson(counter, $"{open}/{req1}", new { expectedRevision = 2, medicineId = "M101", units = 2 });
        Assert.Equal(HttpStatusCode.OK, editUnits.StatusCode);
        var je = await editUnits.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((3, "draft", "matchAgain", 2), (
            je.GetProperty("revision").GetInt32(),
            je.GetProperty("state").GetString(),
            je.GetProperty("next").GetString(),
            je.GetProperty("line").GetProperty("units").GetInt32()));
        // Encounter cleared -> cannot submit productDob before rematch.
        Assert.Equal(HttpStatusCode.Forbidden, (await counter.PostOperation($"{open}/{req1}/verifications",
            new { expectedRevision = 3, type = "productDob", outcome = "pass" })).StatusCode);
        // Rematch customer at rev 3 -> evaluates M101 -> pendingId / productDob.
        var rematch3 = await counter.PostOperation($"{open}/{req1}/verifications",
            new { expectedRevision = 3, type = "customerMatch", name = "Alex Example", birthDate = "2000-01-15" });
        Assert.Equal(HttpStatusCode.OK, rematch3.StatusCode);
        var jr3 = await rematch3.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((3, "pendingId", "productDob"), (
            jr3.GetProperty("revision").GetInt32(),
            jr3.GetProperty("state").GetString(),
            jr3.GetProperty("next").GetString()));
        // Replace M101 with unflagged M102 -> rev 4 draft, rematch -> ready / confirm.
        var swap = await PatchJson(counter, $"{open}/{req1}", new { expectedRevision = 3, medicineId = "M102", units = 2 });
        Assert.Equal(HttpStatusCode.OK, swap.StatusCode);
        var rematch4 = await counter.PostOperation($"{open}/{req1}/verifications",
            new { expectedRevision = 4, type = "customerMatch", name = "Alex Example", birthDate = "2000-01-15" });
        Assert.Equal(HttpStatusCode.OK, rematch4.StatusCode);
        var jr4 = await rematch4.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((4, "ready", "confirm"), (
            jr4.GetProperty("revision").GetInt32(),
            jr4.GetProperty("state").GetString(),
            jr4.GetProperty("next").GetString()));

        // ID02: Unflagged M102 skips prompt; productDob rejected.
        var req2 = await OpenDraft(counter);
        var sel2 = await PatchJson(counter, $"{open}/{req2}", new { expectedRevision = 1, medicineId = "M102", units = 1 });
        Assert.Equal(HttpStatusCode.OK, sel2.StatusCode);
        Assert.Equal("ready", (await sel2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await counter.PostOperation($"{open}/{req2}/verifications",
            new { expectedRevision = 2, type = "productDob", outcome = "pass" })).StatusCode);

        // ID04: Fail and unavailable end processing authority, remain readable via GET status.
        foreach (var outcome in new[] { "fail", "unavailable" })
        {
            var r = await OpenDraft(counter);
            (await PatchJson(counter, $"{open}/{r}", new { expectedRevision = 1, medicineId = "M101", units = 1 })).EnsureSuccessStatusCode();
            var dec = await counter.PostOperation($"{open}/{r}/verifications",
                new { expectedRevision = 2, type = "productDob", outcome });
            Assert.Equal(HttpStatusCode.OK, dec.StatusCode);
            var jd = await dec.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(("refused", "stop"), (jd.GetProperty("state").GetString(), jd.GetProperty("next").GetString()));
            var st = await counter.GetFromJsonAsync<JsonElement>($"{open}/{r}");
            Assert.Equal(("refused", outcome), (st.GetProperty("state").GetString(), st.GetProperty("productOutcome").GetString()));
            Assert.Equal(HttpStatusCode.Conflict, (await counter.PostOperation($"{open}/{r}/cancel", new { expectedRevision = 2 })).StatusCode);
        }

        // ID08: Stock boundaries (11 > 10 usable, expired M104, zero M105, unknown M999, exact 10).
        var reqStock = await OpenDraft(counter);
        Assert.Equal(HttpStatusCode.Conflict, (await PatchJson(counter, $"{open}/{reqStock}", new { expectedRevision = 1, medicineId = "M101", units = 11 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PatchJson(counter, $"{open}/{reqStock}", new { expectedRevision = 1, medicineId = "M104", units = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PatchJson(counter, $"{open}/{reqStock}", new { expectedRevision = 1, medicineId = "M105", units = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PatchJson(counter, $"{open}/{reqStock}", new { expectedRevision = 1, medicineId = "M999", units = 1 })).StatusCode);
        var exact10 = await PatchJson(counter, $"{open}/{reqStock}", new { expectedRevision = 1, medicineId = "M101", units = 10 });
        Assert.Equal(HttpStatusCode.OK, exact10.StatusCode);

        // ID13: Live DOB rule flip -> 409 ruleChanged.
        await seed.Database.ExecuteSqlRawAsync("UPDATE medicines SET dob_check = 0 WHERE medicine_id = 'M101'");
        try
        {
            var changed = await counter.PostOperation($"{open}/{reqStock}/verifications",
                new { expectedRevision = 2, type = "productDob", outcome = "pass" });
            Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
            Assert.Equal("ruleChanged", (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        finally
        {
            await seed.Database.ExecuteSqlRawAsync("UPDATE medicines SET dob_check = 1 WHERE medicine_id = 'M101'");
        }

        // ID22: Locked request returns 409 savePending on GET status and POST cancel; after release, cancel succeeds.
        using (var holder = Open("r"))
        using (var tx = holder.Database.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            await holder.LockRequestForUpdate(reqStock, default);
            var pendingStatus = await counter.GetAsync($"{open}/{reqStock}");
            Assert.Equal(HttpStatusCode.Conflict, pendingStatus.StatusCode);
            Assert.Equal("savePending", (await pendingStatus.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            var pendingCancel = await counter.PostOperation($"{open}/{reqStock}/cancel", new { expectedRevision = 2 });
            Assert.Equal(HttpStatusCode.Conflict, pendingCancel.StatusCode);
            tx.Rollback();
        }
        var cancelled = await counter.PostOperation($"{open}/{reqStock}/cancel", new { expectedRevision = 2 });
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal("cancelled", (await cancelled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString());
        var cancelledStatus = await counter.GetFromJsonAsync<JsonElement>($"{open}/{reqStock}");
        Assert.Equal("cancelled", cancelledStatus.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, cancelledStatus.GetProperty("productOutcome").ValueKind);

        // ID10: Non-counter roles denied.
        foreach (var role in new[] { "inventory", "manager", "administrator" })
        {
            using var other = await SignIn(role, "K51" + role);
            Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"{open}/{req1}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await PatchJson(other, $"{open}/{req1}", new { expectedRevision = 4, medicineId = "M102", units = 1 })).StatusCode);
            (await other.PostAsync(session + "/logout", null)).EnsureSuccessStatusCode();
        }

        (await counter.PostAsync(session + "/logout", null)).EnsureSuccessStatusCode();

        // No live sessions, no bound encounters, stock and completions untouched.
        seed.ChangeTracker.Clear();
        Assert.Equal(0, await seed.Set<StaffSession>().CountAsync(x => x.RevokedAt == null));
        Assert.Equal(0, await seed.Set<SessionEncounter>().CountAsync(x => x.RequestId != null));
        Assert.Equal(stockBefore, JsonSerializer.Serialize(seed.Set<StockBatch>().AsNoTracking().OrderBy(x => x.BatchId).ToArray()));
        Assert.Equal(completionsBefore, await seed.Set<Completion>().CountAsync());
    }
}
