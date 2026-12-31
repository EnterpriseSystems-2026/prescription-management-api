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

public sealed class AuditReviewTests
{
    private sealed class Outage : SaveChangesInterceptor
    {
        public bool Fail;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken token = default)
        {
            if (Fail && data.Context!.ChangeTracker.Entries<AuditEvent>().Any(x => x.Entity.Action == "auditReview"))
                throw new DbUpdateException("Synthetic review outage");
            return new(result);
        }
    }

    [DisposableMySqlFact]
    public async Task AuditReviewHttpRoundTrip()
    {
        await using var seed = Open("m");
        await using var runtime = Open("r");
        var connection = new MySqlConnectionStringBuilder(runtime.Database.GetDbConnection().ConnectionString)
        {
            Password = Environment.GetEnvironmentVariable("PMS_TEST_RUNTIME")
        };
        var reader = new MySqlConnectionStringBuilder(connection.ConnectionString)
        {
            UserID = connection.UserID + "_audit",
            Password = Environment.GetEnvironmentVariable("PMS_TEST_READER")
        };
        await using (var db = new MySqlConnection(reader.ConnectionString))
        {
            await db.OpenAsync();
            using var command = db.CreateCommand();
            command.CommandText = "SELECT @@server_uuid";
            Assert.Equal(Environment.GetEnvironmentVariable("PMS_TEST_UUID"), command.ExecuteScalar());
            foreach (var sql in new[] { "SELECT target_ref FROM audit_events", "SELECT * FROM staff_accounts",
                "INSERT INTO audit_events () VALUES ()", "UPDATE audit_events SET reason='x' WHERE FALSE",
                "DELETE FROM audit_events WHERE FALSE" })
            {
                command.CommandText = sql;
                Assert.Contains(Assert.Throws<MySqlException>(() => command.ExecuteNonQuery()).Number, new[] { 1142, 1143 });
            }
        }
        var password = Guid.NewGuid().ToString("N");
        foreach (var account in seed.Set<StaffAccount>().Where(x => x.IdentityRef.StartsWith("workspace:")))
            account.PasswordHash = new PasswordHasher<StaffAccount>().HashPassword(account, password);
        await seed.SaveChangesAsync();
        seed.ChangeTracker.Clear();

        const string origin = "https://localhost:7100";
        const string session = "/api/v1/session";
        const string path = "/api/v1/audit-events?start=2030-01-01T00:00:00Z&end=2030-01-02T00:00:00Z";
        const string cursor = "X-Audit-Cursor";
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Sessions:Origin"] = origin;
        builder.Configuration["ConnectionStrings:Pms"] = connection.ConnectionString;
        builder.Configuration["Audit:ReaderPassword"] = Environment.GetEnvironmentVariable("PMS_TEST_READER");
        builder.AddStaffSessions();
        var outage = new Outage();
        builder.Services.AddDbContext<PrescriptionContext>(o => o.AddInterceptors(outage));
        await using var app = builder.Build();
        app.Use(SessionEndpoints.Guard);
        app.MapStaffSessions();
        await app.StartAsync();
        using var client = new HttpClient(new CookieContainerHandler { InnerHandler = app.GetTestServer().CreateHandler() })
        { BaseAddress = new Uri(origin) };
        client.DefaultRequestHeaders.Add("Origin", origin);
        client.DefaultRequestHeaders.Add("X-Context-Version", "2");

        async Task Proof()
        {
            var csrf = await client.GetFromJsonAsync<JsonElement>(session + "/csrf");
            client.DefaultRequestHeaders.Remove("X-CSRF-Token");
            client.DefaultRequestHeaders.Add("X-CSRF-Token", csrf.GetProperty("token").GetString());
        }
        async Task Enter(string username, string grant)
        {
            await Proof();
            (await client.PostAsJsonAsync(session, new { username, password })).EnsureSuccessStatusCode();
            await Proof();
            client.DefaultRequestHeaders.Remove("X-Context-Version");
            client.DefaultRequestHeaders.Add("X-Context-Version", "1");
            (await client.PutAsJsonAsync(session + "/workspace", new { grantIds = new[] { grant } })).EnsureSuccessStatusCode();
            client.DefaultRequestHeaders.Remove("X-Context-Version");
            client.DefaultRequestHeaders.Add("X-Context-Version", "2");
        }
        async Task<string> Refused(string url, int status)
        {
            var response = await client.GetAsync(url);
            Assert.Equal(status, (int)response.StatusCode);
            Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.False(response.Headers.Contains(cursor));
            var error = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(5, error.EnumerateObject().Count());
            Assert.False(error.TryGetProperty("events", out _));
            Assert.False(error.TryGetProperty("totalRows", out _));
            return error.GetProperty("correlationId").GetString()!;
        }

        var events = seed.Set<AuditEvent>().AsNoTracking();
        var reviews = events.Where(e => e.ActorStaffId == "S009" && e.Action == "auditReview" && e.Outcome == "success");
        var count = await reviews.CountAsync();
        await Refused(path, 401);
        await Enter("S004", "C4");
        await Refused(path, 403);
        await Enter("S006", "MA");
        await Refused(path, 403);
        await Enter("S005", "I5");
        await Refused(path, 403);
        var reference = await Refused("/api/v1/customers/C001/medication-history", 403);
        var denial = await events.SingleAsync(e => e.CorrelationId == reference);
        await Enter("S009", "ORG");
        var login = await events.Where(x => x.ActorStaffId == "S009" && x.Action == "login")
            .OrderByDescending(x => x.AtUtc).FirstAsync();
        foreach (var bad in new[] { path.Replace("01-02", "02-02"), path.Replace("01-02", "01-01"),
            path.Replace("00Z", "00"), path + "&page=2", path + "&pageSize=101", path + "&action=a&action=b" })
            await Refused(bad, 400);
        client.DefaultRequestHeaders.Add(cursor, "invalid");
        await Refused(path, 400);
        client.DefaultRequestHeaders.Remove(cursor);
        client.DefaultRequestHeaders.Remove("X-Context-Version");
        client.DefaultRequestHeaders.Add("X-Context-Version", "1");
        await Refused(path, 409);
        client.DefaultRequestHeaders.Remove("X-Context-Version");
        client.DefaultRequestHeaders.Add("X-Context-Version", "2");
        await Proof();
        Assert.False((await client.DeleteAsync("/api/v1/audit-events")).IsSuccessStatusCode);
        Assert.False((await client.PatchAsJsonAsync("/api/v1/audit-events", new { })).IsSuccessStatusCode);
        var secret = app.Configuration["Audit:ReaderPassword"];
        app.Configuration["Audit:ReaderPassword"] = "";
        await Refused(path, 503);
        app.Configuration["Audit:ReaderPassword"] = secret;
        outage.Fail = true;
        await Refused(path, 503);
        outage.Fail = false;
        Assert.Equal(count, await reviews.CountAsync());

        async Task<JsonElement[]> Pages(string query, int size)
        {
            var result = new List<JsonElement>();
            string? after = null;
            int? total = null;
            for (var page = 1; ; page++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{query}&pageSize={size}&page={page}");
                if (after != null) request.Headers.Add(cursor, after);
                var response = await client.SendAsync(request);
                response.EnsureSuccessStatusCode();
                Assert.True(response.Headers.CacheControl!.NoStore);
                var body = await response.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal(++count, await reviews.CountAsync());
                Assert.Equal(page, body.GetProperty("page").GetInt32());
                total ??= body.GetProperty("totalRows").GetInt32();
                Assert.Equal(total, body.GetProperty("totalRows").GetInt32());
                var items = body.GetProperty("events").EnumerateArray().ToArray();
                foreach (var item in items)
                {
                    Assert.Equal(10, item.EnumerateObject().Count());
                    Assert.Equal(JsonValueKind.Null, item.GetProperty("targetRef").ValueKind);
                    Assert.Equal(DateTimeKind.Utc, item.GetProperty("atUtc").GetDateTime().Kind);
                    Assert.False(item.TryGetProperty("scopeSnapshot", out _));
                }
                result.AddRange(items);
                if (!response.Headers.TryGetValues(cursor, out var values)) break;
                Assert.Equal(size, items.Length);
                after = Assert.Single(values);
                Assert.True(result.Count < total);
            }
            Assert.Equal(total, result.Count);
            return result.ToArray();
        }

        Assert.Equal(["E736", "E731", "E735", "E734", "E733", "E732", "E739"],
            (await Pages(path, 2)).Select(x => x.GetProperty("eventId").GetString()));
        Assert.Equal(["E736", "E731", "E735", "E733", "E732", "E739"],
            (await Pages(path + "&action=auditReview", 2)).Select(x => x.GetProperty("eventId").GetString()));
        runtime.Add(new AuditEvent
        {
            EventId = "E710", AtUtc = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Action = "fixture71", Outcome = "denied", Reason = "private text", CorrelationId = "kan71",
            TargetRef = "private-target", ScopeSnapshot = """{"storeId":"B","detail":"private-scope"}"""
        });
        await runtime.SaveChangesAsync();
        var redacted = Assert.Single(await Pages(path + "&action=fixture71", 25));
        Assert.DoesNotContain("private", redacted.GetRawText());
        Assert.Equal("redacted", redacted.GetProperty("reason").GetString());
        Assert.Empty(await Pages(path.Replace("01-02", "02-01") + "&action=absent", 100));
        var day = DateTime.UtcNow.Date;
        var today = $"/api/v1/audit-events?start={day:yyyy-MM-dd}T00:00:00Z&end={day.AddDays(1):yyyy-MM-dd}T00:00:00Z";
        var before = await reviews.OrderByDescending(e => e.AtUtc).ThenByDescending(e => e.EventId)
            .Select(e => e.EventId).ToArrayAsync();
        var reviewed = await Pages(today + "&action=auditReview", 3);
        Assert.Equal(before, reviewed.Select(x => x.GetProperty("eventId").GetString()));
        Assert.All(reviewed, x => Assert.Equal("allowed", x.GetProperty("outcome").GetString()));
        var found = Assert.Single(await Pages(today + "&action=HistoryRead", 100),
            e => e.GetProperty("correlationId").GetString() == reference);
        Assert.Equal(denial.EventId, found.GetProperty("eventId").GetString());
        Assert.Equal("S005", found.GetProperty("actorStaffId").GetString());
        Assert.Equal("inventory", found.GetProperty("role").GetString());
        Assert.Equal("denied", found.GetProperty("outcome").GetString());
        Assert.Equal(denial.Reason, found.GetProperty("reason").GetString());
        Assert.Equal("B", Assert.Single(found.GetProperty("storeIds").EnumerateArray()).GetString());
        var signIn = Assert.Single(await Pages(today + "&action=login", 100),
            e => e.GetProperty("eventId").GetString() == login.EventId);
        Assert.Equal("S009", signIn.GetProperty("actorStaffId").GetString());
        Assert.Equal(login.CorrelationId, signIn.GetProperty("correlationId").GetString());
        Assert.True(await new GrantMaintenance(seed).EndAsync("S009", "ORG", day));
        await Refused(path, 403);
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>(session)).GetProperty("active").EnumerateArray());
        Assert.Equal(count, await reviews.CountAsync());
        await Proof();
        Assert.Equal(204, (int)(await client.PostAsync(session + "/logout", null)).StatusCode);
        Assert.False(await seed.Set<StaffSession>().AnyAsync(x => x.RevokedAt == null));
    }
}
