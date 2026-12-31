using System.Net.Http.Json;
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
using static PrescriptionManagement.Api.Tests.SessionPersistenceTests;

namespace PrescriptionManagement.Api.Tests;

public sealed class ReportApiTests
{
    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2027, 1, 17, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class Outage : SaveChangesInterceptor
    {
        public bool Fail;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken token = default)
        {
            if (Fail && data.Context!.ChangeTracker.Entries<AuditEvent>().Any(x => x.Entity.Action == "PrescriptionReport"))
                throw new DbUpdateException("Synthetic report audit outage");
            return new(result);
        }
    }

    [DisposableMySqlFact]
    public async Task ReportHttpRoundTrip()
    {
        await using var db = Open("m");
        await using var runtime = Open("r");
        Assert.Empty(db.Set<Completion>());
        Assert.Empty(db.Set<Medicine>());
        var password = Guid.NewGuid().ToString("N");
        foreach (var account in db.Set<StaffAccount>().Where(a => a.IdentityRef.StartsWith("K51")))
            account.PasswordHash = new PasswordHasher<StaffAccount>().HashPassword(account, password);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var day = new DateTime(2027, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var grants = new GrantMaintenance(db);
        Assert.True(await grants.AddAsync(new("MB81", "K51manager", "manager", "B", day, null)));

        void Seed(string id, DateTime at, string customer, string medicine, int units, string owner = "K51counter",
            string state = "completed")
        {
            db.Add(new PrescriptionRequest
            {
                RequestId = id, CustomerId = customer, OpenedBy = owner, OpenedAt = day.AddDays(-1),
                UpdatedAt = at, State = state
            });
            db.Add(new RequestItem
            {
                RequestId = id, ItemId = id, MedicineId = medicine, Units = units,
                UsableAfter = state == "completed" ? 0 : null,
                MedicineNameSnapshot = state == "completed" ? "Private snapshot" : null
            });
            if (state == "completed")
                db.Add(new Completion { RequestId = id, ConfirmedBy = owner, ReceiptRef = id, CompletedAt = at });
        }
        foreach (var id in new[] { "M101", "M102" })
            db.Add(new Medicine { MedicineId = id, DisplayName = "Private name", DobCheck = false });
        Seed("P01", day, "C001", "M101", 1);
        Seed("P02", day.AddMinutes(1439), "C002", "M102", 2);
        Seed("P03", day.AddDays(1), "C001", "M102", 3, "K51B");
        Seed("refused81", day, "C001", "M101", 10, state: "refused");
        await db.SaveChangesAsync();
        var fixture = db.ChangeTracker.Entries().Select(x => x.Entity).ToArray();
        db.ChangeTracker.Clear();
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            Seed("rolled81", day, "C001", "M101", 20);
            await db.SaveChangesAsync();
            await tx.RollbackAsync();
            db.ChangeTracker.Clear();
        }

        const string session = "/api/v1/session";
        const string path = "/api/v1/reports/prescriptions";
        const string date = "from=2027-01-15&to=2027-01-15";
        const string origin = "https://localhost:7100";
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Sessions:Origin"] = origin;
        builder.Configuration["ConnectionStrings:Pms"] = new MySqlConnectionStringBuilder(
            runtime.Database.GetDbConnection().ConnectionString)
        {
            Password = Environment.GetEnvironmentVariable("PMS_TEST_RUNTIME")
        }.ConnectionString;
        builder.AddStaffSessions();
        builder.Services.AddSingleton<TimeProvider>(new Clock());
        var outage = new Outage();
        builder.Services.AddDbContext<PrescriptionContext>(o => o.AddInterceptors(outage));
        await using var app = builder.Build();
        app.Use(SessionEndpoints.Guard);
        app.MapStaffSessions();
        await app.StartAsync();
        using var client = new HttpClient(new CookieContainerHandler { InnerHandler = app.GetTestServer().CreateHandler() })
        { BaseAddress = new Uri(origin) };
        client.DefaultRequestHeaders.Add("Origin", origin);
        void Version(int value)
        {
            client.DefaultRequestHeaders.Remove("X-Context-Version");
            client.DefaultRequestHeaders.Add("X-Context-Version", value.ToString());
        }
        async Task Proof()
        {
            var proof = await client.GetFromJsonAsync<JsonElement>(session + "/csrf");
            client.DefaultRequestHeaders.Remove("X-CSRF-Token");
            client.DefaultRequestHeaders.Add("X-CSRF-Token", proof.GetProperty("token").GetString());
        }
        async Task Enter(string role, params string[] grantIds)
        {
            await Proof();
            (await client.PostAsJsonAsync(session, new { username = "K51" + role, password })).EnsureSuccessStatusCode();
            await Proof();
            Version(1);
            (await client.PutAsJsonAsync(session + "/workspace", new { grantIds })).EnsureSuccessStatusCode();
            Version(2);
        }
        async Task Denied(string query, int status)
        {
            var response = await client.GetAsync(path + "?" + query);
            Assert.Equal(status, (int)response.StatusCode);
            Assert.True(response.Headers.CacheControl!.NoStore);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(5, body.EnumerateObject().Count());
            Assert.DoesNotContain(body.EnumerateObject(), x => x.Name.StartsWith("total") || x.Name == "rows");
        }
        async Task<JsonElement> Check(string query, int count, int units, params string[] expected)
        {
            var response = await client.GetAsync(path + "?" + query);
            response.EnsureSuccessStatusCode();
            Assert.True(response.Headers.CacheControl!.NoStore);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(7, body.EnumerateObject().Count());
            Assert.Equal(count, body.GetProperty("totalPrescriptions").GetInt32());
            Assert.Equal(count, body.GetProperty("totalRows").GetInt32());
            Assert.Equal(units, body.GetProperty("totalUnits").GetInt32());
            var rows = body.GetProperty("rows").EnumerateArray().ToArray();
            Assert.Equal(expected, rows.Select(row => row.GetProperty("receiptRef").GetString()));
            foreach (var row in rows)
            {
                Assert.Equal(6, row.EnumerateObject().Count());
                Assert.Equal(DateTimeKind.Utc, row.GetProperty("completedAt").GetDateTime().Kind);
                Assert.True(row.GetProperty("units").GetInt32() > 0);
                Assert.True(Identifier.IsValid(row.GetProperty("medicineId").GetString()));
                Assert.True(Identifier.IsValid(row.GetProperty("customerId").GetString()));
                Assert.True(Identifier.IsValid(row.GetProperty("storeId").GetString()));
            }
            return body.GetProperty("filters");
        }

        Version(2);
        await Denied("", 401);
        await Enter("counter", "K51counter");
        await Denied("", 403);
        await Enter("inventory", "K51inventory");
        await Denied("", 403);
        await Enter("manager", "K51manager");
        var own = await Check("", 2, 3, "P02", "P01");
        Assert.Equal("A", Assert.Single(own.GetProperty("storeIds").EnumerateArray()).GetString());
        await Denied("storeId=B", 403);
        await Denied("storeId=A&storeId=B", 403);
        await Check("from=2027-01-16", 0, 0);
        await Enter("manager", "K51manager", "MB81");
        await Check("", 3, 6, "P03", "P02", "P01");
        await Check(date, 2, 3, "P02", "P01");
        await Check("customerId=C001", 2, 4, "P03", "P01");
        await Check("medicineId=M102", 2, 5, "P03", "P02");
        var filters = await Check(date + "&customerId=C001&medicineId=M101", 1, 1, "P01");
        Assert.Equal("C001", filters.GetProperty("customerId").GetString());
        Assert.Equal("M101", filters.GetProperty("medicineId").GetString());
        Assert.Equal("2027-01-15", filters.GetProperty("from").GetString());
        Assert.Equal("2027-01-15", filters.GetProperty("to").GetString());
        await Check(date + "&customerId=C001&medicineId=M102", 0, 0);
        await Check("storeId=B", 1, 3, "P03");
        await Check("storeId=A&storeId=B&page=2&pageSize=1", 3, 6, "P02");
        await Check("page=4&pageSize=1", 3, 6);
        await Denied("from=2027-01-16&to=2027-01-15", 422);
        foreach (var bad in new[] { "from=2027-02-30", "pageSize=101", "storeId=A&storeId=A",
            "customerId=C001&customerId=C002", "unexpected=x" }) await Denied(bad, 400);
        Version(1);
        await Denied("", 409);
        Version(2);
        outage.Fail = true;
        await Denied("", 503);
        outage.Fail = false;
        Assert.True(await grants.EndAsync("K51manager", "MB81", day.AddDays(2)));
        await Denied("", 403);
        await Enter("administrator", "K51administrator");
        await Check("", 3, 6, "P03", "P02", "P01");
        await Denied("storeId=unknown", 403);
        var b = db.Set<Store>().Single(x => x.StoreId == "B");
        var zone = b.TimeZone;
        b.TimeZone = "America/New_York";
        await db.SaveChangesAsync();
        await Check(date, 3, 6, "P03", "P02", "P01");
        await Check("from=2027-01-16", 0, 0);
        b.TimeZone = zone;
        await Proof();
        (await client.PostAsync(session + "/logout", null)).EnsureSuccessStatusCode();
        Assert.False(db.Set<StaffSession>().Any(x => x.RevokedAt == null));
        Assert.True(db.Set<AuditEvent>().Any(x => x.Action == "PrescriptionReport" && x.Outcome == "success"));
        db.RemoveRange(fixture);
        await db.SaveChangesAsync();
        Assert.Empty(db.Set<Completion>());
        Assert.Empty(db.Set<Medicine>());
    }
}
