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

public sealed class HistoryApiTests(ITestOutputHelper output)
{
    [Fact]
    public void HistorySortsKnownDatesThenOrdinalSourceAndReference()
    {
        var day = new DateOnly(2027, 7, 10);
        var result = MedicationHistory.Build(null, [
            new("prior", "B", "X", null), new("prior", "A", "X", day),
            new("completed", "a", "X", day), new("completed", "Z", "X", day),
            new("prior", "A0", "X", null), new("prior", "C", "X", day.AddDays(1))
        ]);
        Assert.Equal("recorded", result.Status);
        Assert.Null(result.ReviewedAt);
        Assert.Equal(new[] { "C", "Z", "a", "A", "A0", "B" }, result.Entries.Select(x => x.Reference));
        Assert.Equal("unknown", MedicationHistory.Build(null, []).Status);
        Assert.Equal("reviewedEmpty", MedicationHistory.Build(DateTime.UtcNow, []).Status);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2027, 7, 12, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AuditProbe : SaveChangesInterceptor
    {
        public bool Fail;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Fail && data.Context!.ChangeTracker.Entries<AuditEvent>().Any(e => e.Entity.Reason == "historyRead"))
                throw new DbUpdateException("Synthetic audit outage");
            return new(result);
        }
    }

    private sealed class ReaderProbe : DbCommandInterceptor
    {
        public int Count;
        public TimeSpan Duration;
        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
            CommandExecutedEventData data, DbDataReader result, CancellationToken cancellationToken = default)
        {
            Count++;
            Duration += data.Duration;
            return new(result);
        }
    }

    [DisposableMySqlFact]
    public async Task HistoryHttpRoundTrip()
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
        const string open = "/api/v1/prescriptions";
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
        async Task<string> Match(string id, string date, string name = "Alex Example")
        {
            using var msg = new HttpRequestMessage(HttpMethod.Post, open)
            { Content = JsonContent.Create(new { customerId = id, name, birthDate = date }) };
            msg.Headers.Add("X-Context-Version", version.ToString());
            using var response = await client.SendAsync(msg);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("requestId").GetString()!;
        }
        async Task<JsonElement> Read(string? request, string customer = "C001", int status = 200, string? code = null,
            int? context = null)
        {
            using var msg = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/customers/{customer}/medication-history");
            if (request != null) msg.Headers.Add("X-Request-Id", request);
            if (context != 0) msg.Headers.Add("X-Context-Version", (context ?? version).ToString());
            using var response = await client.SendAsync(msg);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(status, (int)response.StatusCode);
            if (code != null)
            {
                Assert.Equal(code, body.GetProperty("code").GetString());
                Assert.Equal(5, body.EnumerateObject().Count());
                Assert.DoesNotContain("entries", body.ToString());
                Assert.DoesNotContain("M101", body.ToString());
            }
            return body;
        }

        await Read("R61A", status: 401, code: "unauthenticated");
        foreach (var role in new[] { "inventory", "manager", "administrator" })
        {
            await Login(role);
            await Read("R61A", status: 403, code: "accessDenied");
            (await client.PostAsync(session + "/logout", null)).EnsureSuccessStatusCode();
        }
        await Login("counter");
        var first = await Match("C001", "2000-01-15");
        await Read(null, status: 400, code: "invalidRequest");
        await Read(first, status: 400, code: "invalidRequest", context: 0);
        await Read(first, "C002", 404, "notFound");
        await Read(first, "C999", 404, "notFound");
        await Read("R61A", status: 403, code: "accessDenied");
        var requests = writer.Set<PrescriptionRequest>().Count();
        var checks = writer.Set<Verification>().Count();
        var history = await Read(first);
        Assert.Equal(3, history.EnumerateObject().Count());
        Assert.Equal("recorded", history.GetProperty("status").GetString());
        Assert.Equal(DateTimeKind.Utc, history.GetProperty("reviewedAt").GetDateTime().Kind);
        var entries = history.GetProperty("entries").EnumerateArray().ToArray();
        Assert.All(entries, e => Assert.Equal(4, e.EnumerateObject().Count()));
        Assert.Equal(new[] { "IR61A", "IR61B", "H02", "H01" }, entries.Select(e => e.GetProperty("reference").GetString()));
        Assert.Equal(new[] { "completed", "completed", "prior", "prior" }, entries.Select(e => e.GetProperty("source").GetString()));
        Assert.Equal(new[] { "Original M101", "Original M101", "Sample item M102", "Sample item M103" },
            entries.Select(e => e.GetProperty("medicineName").GetString()));
        Assert.Equal(new[] { "2027-07-11", "2027-07-10", "2026-12-04", "2026-10-21" },
            entries.Select(e => e.GetProperty("takenOn").GetString()));
        Assert.Equal(history.GetRawText(), (await Read(first)).GetRawText());
        Assert.Equal(requests, writer.Set<PrescriptionRequest>().Count());
        Assert.Equal(checks, writer.Set<Verification>().Count());
        Assert.Equal(2, writer.Set<PriorMedication>().Count());
        Assert.Equal(6, writer.Set<RequestItem>().Count());
        Assert.Equal(3, writer.Set<Completion>().Count());
        audit.Fail = true;
        await Read(first, status: 503, code: "auditUnavailable");
        audit.Fail = false;

        await SelectStore("K51B");
        await Read(first, status: 409, code: "staleContext", context: 2);
        await Read(first, status: 403, code: "accessDenied");
        var second = await Match("C001", "2000-01-15");
        Assert.Equal(history.GetRawText(), (await Read(second)).GetRawText());
        var other = await Match("C002", "1995-03-21");
        await Read(second, status: 403, code: "accessDenied");
        var single = await Read(other, "C002");
        Assert.Equal("recorded", single.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, single.GetProperty("reviewedAt").ValueKind);
        Assert.Equal("IR61C", Assert.Single(single.GetProperty("entries").EnumerateArray()).GetProperty("reference").GetString());
        var corrected = writer.Set<Customer>().Single(x => x.CustomerId == "C002");
        corrected.FullName = "Alex Corrected";
        await writer.SaveChangesAsync();
        await Read(other, "C002", 403, "accessDenied");

        var revised = await Match("C001", "2000-01-15");
        writer.Set<PrescriptionRequest>().Single(x => x.RequestId == revised).Revision++;
        await writer.SaveChangesAsync();
        await Read(revised, status: 403, code: "accessDenied");

        var last = await Match("C004", "1991-02-08", "Lee Fiction");
        Assert.Equal("reviewedEmpty", (await Read(last, "C004")).GetProperty("status").GetString());
        var person = writer.Set<Customer>().Single(x => x.CustomerId == "C004");
        person.HistoryReviewedAt = null;
        await writer.SaveChangesAsync();
        Assert.Equal("unknown", (await Read(last, "C004")).GetProperty("status").GetString());

        int seeded = 0;
        int? baseline = null;
        foreach (var size in new[] { 0, 2, 10, 50, 100, 500, 1000 })
        {
            for (; seeded < size; seeded++)
                writer.Add(new PriorMedication
                {
                    PriorId = $"PT{seeded:D4}",
                    CustomerId = "C004",
                    SourceRef = $"bench/{seeded}",
                    MedicineName = "Sample",
                    TakenOn = seeded % 2 == 0 ? new DateOnly(2026, 12, 1) : null
                });
            await writer.SaveChangesAsync();
            writer.ChangeTracker.Clear();
            var page = await Read(last, "C004");
            var all = page.GetProperty("entries").EnumerateArray().ToArray();
            Assert.Equal(Enumerable.Range(0, size).OrderBy(i => i % 2).Select(i => $"PT{i:D4}"),
                all.Select(e => e.GetProperty("reference").GetString()));
            Assert.All(all.Skip(size / 2), e => Assert.Equal(JsonValueKind.Null, e.GetProperty("takenOn").ValueKind));
            var times = new double[20];
            var before = readers.Duration;
            var allocated = GC.GetTotalAllocatedBytes(true);
            for (int n = 0; n < times.Length; n++)
            {
                int start = readers.Count;
                var stamp = Stopwatch.GetTimestamp();
                var result = await Read(last, "C004");
                times[n] = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
                baseline ??= readers.Count - start;
                Assert.True(baseline > 0);
                Assert.Equal(baseline.Value, readers.Count - start);
                Assert.Equal(size, result.GetProperty("entries").GetArrayLength());
            }
            var bytes = (GC.GetTotalAllocatedBytes(true) - allocated) / times.Length;
            Array.Sort(times);
            output.WriteLine($"PT59 {size} p95={times[18]:F1} ms readers={baseline} meanReaderMs={(readers.Duration - before).TotalMilliseconds / times.Length:F2} alloc={bytes} json={System.Text.Encoding.UTF8.GetByteCount(page.GetRawText())}");
        }

        Assert.True(await new GrantMaintenance(writer).EndAsync("K51counter", "K51B", clock.Now.UtcDateTime));
        await Read(last, "C004", 403, "contextRevoked");
        (await client.PostAsync(session + "/logout", null)).EnsureSuccessStatusCode();
        clock.Now = clock.Now.AddMinutes(2);
        await Login("counter");
        var expiring = await Match("C001", "2000-01-15");
        clock.Now = clock.Now.AddDays(1);
        await Read(expiring, status: 401, code: "unauthenticated");
        var events = writer.Set<AuditEvent>().Where(x => x.Action == "HistoryRead");
        Assert.True(events.Any(x => x.Reason == "historyRead" && x.ActorStaffId == "K51counter" && x.Outcome == "success"));
        Assert.True(events.Any(x => x.ActorStaffId == "K51manager" && x.Outcome == "denied"));
    }
}
