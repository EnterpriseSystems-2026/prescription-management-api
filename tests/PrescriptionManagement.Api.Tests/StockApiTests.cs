using System.Data.Common;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using PrescriptionManagement.Api.Authentication;
using PrescriptionManagement.Api.Persistence;
using Xunit.Abstractions;
using static PrescriptionManagement.Api.Tests.SessionPersistenceTests;

namespace PrescriptionManagement.Api.Tests;

public sealed class StockApiTests(ITestOutputHelper output)
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2027, 1, 15, 3, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AuditProbe : SaveChangesInterceptor
    {
        public bool Fail;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Fail && data.Context!.ChangeTracker.Entries<AuditEvent>().Any(e => e.Entity.Reason == "stockRead"))
                throw new DbUpdateException("Synthetic audit outage");
            return new(result);
        }
    }

    private sealed class ReaderProbe : DbCommandInterceptor
    {
        public int Count;
        public bool Outage;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Outage && command.CommandText.Contains("stock_batches"))
                throw new InvalidOperationException("Synthetic stock outage");
            return new(result);
        }
        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
            CommandExecutedEventData data, DbDataReader result, CancellationToken cancellationToken = default)
        {
            Count++;
            return new(result);
        }
    }

    [DisposableMySqlFact]
    public async Task StockHttpRoundTrip()
    {
        await using var writer = Open("m");
        await using var runtime = Open("r");
        var connection = new MySqlConnectionStringBuilder(runtime.Database.GetDbConnection().ConnectionString)
        {
            Password = Environment.GetEnvironmentVariable("PMS_TEST_RUNTIME")
        };
        var password = Guid.NewGuid().ToString("N");
        var accounts = writer.Set<StaffAccount>().Where(x => x.IdentityRef.StartsWith("K51")).ToList();
        Assert.Equal(4, accounts.Count);
        foreach (var account in accounts)
            account.PasswordHash = new PasswordHasher<StaffAccount>().HashPassword(account, password);
        writer.Set<Store>().Single(x => x.StoreId == "B").TimeZone = "America/New_York";
        await writer.SaveChangesAsync();
        writer.ChangeTracker.Clear();

        var clock = new Clock();
        var audit = new AuditProbe();
        var readers = new ReaderProbe();
        const string origin = "https://localhost:7100";
        const string session = "/api/v1/session";

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Sessions:Origin"] = origin;
        builder.Configuration["ConnectionStrings:Pms"] = connection.ConnectionString;
        builder.AddStaffSessions();
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddDbContext<PrescriptionContext>(o => o.AddInterceptors(audit, readers));
        await using var app = builder.Build();
        app.Use(SessionEndpoints.Guard);
        app.MapStaffSessions();
        await app.StartAsync();
        using var client = new HttpClient(new CookieContainerHandler { InnerHandler = app.GetTestServer().CreateHandler() })
        { BaseAddress = new Uri(origin) };
        client.DefaultRequestHeaders.Add("Origin", origin);

        async Task Proof()
        {
            var token = (await client.GetFromJsonAsync<JsonElement>(session + "/csrf")).GetProperty("token").GetString();
            client.DefaultRequestHeaders.Remove("X-CSRF-Token");
            client.DefaultRequestHeaders.Add("X-CSRF-Token", token);
        }
        int version = 1;
        async Task SelectStore(string id)
        {
            client.DefaultRequestHeaders.Remove("X-Context-Version");
            client.DefaultRequestHeaders.Add("X-Context-Version", version.ToString());
            (await client.PutAsJsonAsync(session + "/workspace", new { grantIds = new[] { id } })).EnsureSuccessStatusCode();
            version++;
            client.DefaultRequestHeaders.Remove("X-Context-Version");
            await Proof();
        }
        async Task Login(string role)
        {
            await Proof();
            var username = "K51" + role;
            (await client.PostAsJsonAsync(session, new { username, password })).EnsureSuccessStatusCode();
            version = 1;
            await Proof();
            await SelectStore(username);
        }
        const string a = "/api/v1/stores/A/";
        const string b = "/api/v1/stores/B/";
        const string inventory = "inventory?medicineId=";
        const string summary = "availability?medicineId=";
        async Task<JsonElement> Read(string url, int status = 200, string? code = null, int? context = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (context != 0) request.Headers.Add("X-Context-Version", (context ?? version).ToString());
            using var response = await client.SendAsync(request);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(status == (int)response.StatusCode, $"{url} expected {status}, got {response.StatusCode} {body}");
            if (code != null)
            {
                Assert.Equal(code, body.GetProperty("code").GetString());
                Assert.Equal(5, body.EnumerateObject().Count());
                Assert.Equal(32, body.GetProperty("correlationId").GetString()!.Length);
                Assert.DoesNotContain("M101", body.ToString());
            }
            return body;
        }
        async Task Logout() => (await client.PostAsync(session + "/logout", null)).EnsureSuccessStatusCode();
        var grants = new GrantMaintenance(writer);
        Assert.True(await grants.AddAsync(new("K55B", "K51inventory", "inventory", "B", clock.Now.UtcDateTime, null)));
        var original = writer.Set<StockBatch>().AsNoTracking().OrderBy(x => x.BatchId).ToArray();
        Assert.Equal(8, original.Length);
        await Read(a + summary + "M101", 401, "unauthenticated");
        await Login("counter");
        var view = await Read(a + summary + "M101");
        Assert.Equal(9, view.EnumerateObject().Count());
        Assert.Equal(10, view.GetProperty("usableUnits").GetInt32());
        Assert.Equal("available", view.GetProperty("availability").GetString());
        Assert.True(view.GetProperty("dobCheck").GetBoolean());
        Assert.False(view.GetProperty("lowStock").GetBoolean());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("warningText").ValueKind);
        await Read(a + inventory + "M101", 403, "accessDenied");
        await Read(b + summary + "M101", 403, "accessDenied");
        await Read(b + summary + "M999", 403, "accessDenied");
        await Read(a + summary + "M101", 400, "invalidRequest", 0);
        foreach (var query in new[] { "availability", summary, summary + "?", summary + "M101&medicineId=M102",
            summary + "M101&storeId=B" })
            await Read(a + query, 400, "invalidRequest");
        await Logout();

        await Login("manager");
        Assert.Equal(view.ToString(), (await Read(a + summary + "M101")).ToString());
        await Read(a + inventory + "M101");
        await Read(b + inventory + "M101", 403, "accessDenied");
        await Logout();
        await Login("administrator");
        foreach (var store in new[] { a, b })
        {
            var result = await Read(store + inventory + "M101");
            var info = await Read(store + summary + "M101");
            Assert.Equal(info.ToString(), result.GetProperty("summary").ToString());
            Assert.Equal(store == a ? "2027-01-15" : "2027-01-14", info.GetProperty("businessDate").GetString());
        }
        await Read("/api/v1/stores/Fake/" + inventory + "M999", 403, "accessDenied");
        clock.Now = clock.Now.AddHours(24);
        await Read(a + summary + "M101", 401, "unauthenticated");

        await Login("inventory");
        var first = await Read(a + inventory + "M101");
        Assert.Equal(15, first.GetProperty("physicalUnits").GetInt32());
        var lots = first.GetProperty("batches").EnumerateArray().ToArray();
        Assert.Equal(new[] { "A0", "A1", "A2" }, lots.Select(x => x.GetProperty("batchId").GetString()));
        Assert.Equal(new[] { 0, 4, 6 }, lots.Select(x => x.GetProperty("usableUnits").GetInt32()));
        Assert.Equal(first.GetProperty("summary").ToString(), (await Read(a + summary + "M101")).ToString());
        await SelectStore("K55B");
        await Read(a + inventory + "M101", 409, "staleContext", version - 1);
        var other = await Read(b + inventory + "M101");
        Assert.Equal("B1", Assert.Single(other.GetProperty("batches").EnumerateArray()).GetProperty("batchId").GetString());
        Assert.Equal(24, other.GetProperty("physicalUnits").GetInt32());
        Assert.Equal(24, other.GetProperty("summary").GetProperty("usableUnits").GetInt32());
        await SelectStore("K51inventory");
        Assert.Equal(first.ToString(), (await Read(a + inventory + "M101")).ToString());
        foreach (var id in new[] { "M103", "M104", "M105" })
        {
            var item = await Read(a + inventory + id);
            var info = item.GetProperty("summary");
            Assert.Equal(id == "M104" ? "expiredOnly" : "outOfStock", info.GetProperty("availability").GetString());
            Assert.Equal(id == "M103" ? 0 : 1, item.GetProperty("batches").GetArrayLength());
            Assert.True(info.GetProperty("lowStock").GetBoolean());
            Assert.Contains(id, info.GetProperty("warningText").GetString());
        }
        await Read(a + summary + "M999", 404, "unknownMedicine");
        audit.Fail = true;
        await Read(a + inventory + "M101", 503, "auditUnavailable");
        audit.Fail = false;
        readers.Outage = true;
        await Read(a + summary + "M101", 503, "unavailable");
        readers.Outage = false;

        var size = 0;
        int? expectedQueries = null;
        foreach (var target in new[] { 1, 10, 100, 1000 })
        {
            while (size < target)
            {
                var id = $"K55_{size++:D4}";
                writer.Add(new StockBatch
                {
                    BatchId = id,
                    LotCode = id,
                    StoreId = "A",
                    MedicineId = "M103",
                    ExpiresOn = new(2027, 2, 1),
                    OnHand = 1
                });
            }
            await writer.SaveChangesAsync();
            var times = new List<double>();
            int bytes = 0;
            for (int run = 0; run < 20; run++)
            {
                readers.Count = 0;
                var start = Stopwatch.GetTimestamp();
                var result = await Read(a + inventory + "M103");
                times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                expectedQueries ??= readers.Count;
                Assert.Equal(expectedQueries.Value, readers.Count);
                Assert.Equal(target, result.GetProperty("physicalUnits").GetInt32());
                var ids = result.GetProperty("batches").EnumerateArray().Select(x => x.GetProperty("batchId").GetString());
                Assert.Equal(Enumerable.Range(0, target).Select(i => $"K55_{i:D4}"), ids);
                bytes = System.Text.Encoding.UTF8.GetByteCount(result.GetRawText());
            }
            output.WriteLine($"PT55 rows={target} bytes={bytes} readers={expectedQueries} p95={times.Order().ElementAt(18):F1}ms");
            Assert.Equal(first.ToString(), (await Read(a + inventory + "M101")).ToString());
        }
        writer.RemoveRange(writer.ChangeTracker.Entries<StockBatch>().Select(x => x.Entity).ToArray());
        await writer.SaveChangesAsync();
        writer.ChangeTracker.Clear();
        await SelectStore("K55B");
        clock.Now = clock.Now.AddMinutes(1);
        Assert.True(await grants.EndAsync("K51inventory", "K55B", clock.Now.UtcDateTime));
        await Read(b + inventory + "M101", 403, "contextRevoked");
        await Logout();
        Assert.Equal(JsonSerializer.Serialize(original),
            JsonSerializer.Serialize(writer.Set<StockBatch>().AsNoTracking().OrderBy(x => x.BatchId).ToArray()));
        Assert.True(writer.Set<AuditEvent>().Any(e => e.Reason == "stockRead" && e.ActorStaffId == "K51inventory"));
        Assert.True(writer.Set<AuditEvent>().Any(e => e.Reason == "unknownMedicine" && e.Outcome == "denied"));
    }
}
