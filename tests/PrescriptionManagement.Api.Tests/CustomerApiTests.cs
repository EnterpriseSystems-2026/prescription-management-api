using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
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
using static PrescriptionManagement.Api.Tests.SessionPersistenceTests;

namespace PrescriptionManagement.Api.Tests;

public sealed class CustomerApiTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2027, 1, 14, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void NameComparisonPreservesMeaningfulDifferences()
    {
        Assert.Equal("Joël O'Neil", CustomerFlow.Normalise("  Joe\u0308l\t O'Neil  "));
        Assert.NotEqual("Joel ONeil", CustomerFlow.Normalise("Joël O'Neil"));
    }

    [Fact]
    public async Task StaffWindowIsAtomicAndExpiresExactlyAtSixtySeconds()
    {
        var clock = new Clock();
        var window = new CustomerWindow(clock, new ConfigurationBuilder().Build());
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => window.Admit("A"))));
        Assert.Equal(5, results.Count(x => x == 0));
        Assert.Single(results, x => x == 60);
        Assert.Equal(0, window.Admit("B"));
        clock.Now = clock.Now.AddMilliseconds(59999);
        Assert.Equal(1, window.Admit("A"));
        clock.Now = clock.Now.AddMilliseconds(1);
        Assert.Equal(0, window.Admit("A"));
    }

    private sealed class Probe : SaveChangesInterceptor
    {
        public string? Fail;
        public int Pause;
        public bool FailClearance;
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken token = default)
        {
            var reason = data.Context!.ChangeTracker.Entries<AuditEvent>().SingleOrDefault()?.Entity.Reason;
            if (FailClearance && data.Context.ChangeTracker.Entries<SessionEncounter>().Any())
            {
                FailClearance = false;
                throw new DbUpdateException("Synthetic clearance outage");
            }
            if (reason != null && reason == Fail) throw new DbUpdateException("Synthetic audit outage");
            if (reason == "lookupStarted" && Interlocked.Exchange(ref Pause, 0) == 1)
            {
                Started.TrySetResult();
                await Resume.Task.WaitAsync(TimeSpan.FromSeconds(20), token);
            }
            return result;
        }
    }

    [DisposableMySqlFact]
    public async Task CustomerHttpRoundTrip()
    {
        await using var seed = Open("m");
        await using var runtime = Open("r");
        var connection = new MySqlConnectionStringBuilder(runtime.Database.GetDbConnection().ConnectionString)
        {
            Password = Environment.GetEnvironmentVariable("PMS_TEST_RUNTIME")
        };
        var clock = new Clock();
        var password = Guid.NewGuid().ToString("N");
        var grants = new GrantMaintenance(seed);
        foreach (var role in new[] { "counter", "inventory", "manager", "administrator" })
        {
            var id = "K51" + role;
            var account = new StaffAccount
            {
                IdentityRef = id,
                NormalizedUserName = id.ToUpperInvariant(),
                Enabled = true,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                PasswordHash = ""
            };
            account.PasswordHash = new PasswordHasher<StaffAccount>().HashPassword(account, password);
            seed.AddRange(account, new Staff { StaffId = id, IdentityRef = id, DisplayName = "Fixture " + role });
            await seed.SaveChangesAsync();
            seed.ChangeTracker.Clear();
            Assert.True(await grants.AddAsync(new(id, id, role, role == "administrator" ? null : "A", clock.Now.UtcDateTime, null)));
        }
        Assert.True(await grants.AddAsync(new("K51B", "K51counter", "counter", "B", clock.Now.UtcDateTime, null)));
        const string origin = "https://localhost:7100";
        const string session = "/api/v1/session";
        const string open = "/api/v1/prescriptions";
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Sessions:Origin"] = origin;
        builder.Configuration["ConnectionStrings:Pms"] = connection.ConnectionString;
        builder.AddStaffSessions();
        builder.Services.AddSingleton<TimeProvider>(clock);
        var probe = new Probe();
        builder.Services.AddDbContext<PrescriptionContext>(o => o.AddInterceptors(probe));
        await using var app = builder.Build();
        app.Use(SessionEndpoints.Guard);
        app.MapStaffSessions();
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
        async Task Choose(string grant, int version)
        {
            Version(version);
            (await client.PutAsJsonAsync(session + "/workspace", new { grantIds = new[] { grant } })).EnsureSuccessStatusCode();
            Version(version + 1);
            await Proof();
        }
        async Task Login(string role)
        {
            await Proof();
            var username = "K51" + role;
            (await client.PostAsJsonAsync(session, new { username, password })).EnsureSuccessStatusCode();
            await Proof();
            await Choose(username, 1);
        }
        async Task Refused(HttpResponseMessage response, int status, string code)
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(code, body.GetProperty("code").GetString());
            Assert.Equal(status, (int)response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Equal(5, body.EnumerateObject().Count());
            Assert.DoesNotContain("Example", body.ToString());
        }
        Task<HttpResponseMessage> Match(string customerId = "C001", string name = " ALEX  example ", string birthDate = "2000-01-15")
            => client.PostAsJsonAsync(open, new { customerId, name, birthDate });
        Task<HttpResponseMessage> Profile(string request, string customer = "C001")
        {
            var message = new HttpRequestMessage(HttpMethod.Get, "/api/v1/customers/" + customer);
            message.Headers.Add("X-Request-Id", request);
            return client.SendAsync(message);
        }
        Task<HttpResponseMessage> Recheck(string request, int expectedRevision = 1, string name = "Alex Example") =>
            client.PostAsJsonAsync(open + "/" + request + "/verifications",
                new { type = "customerMatch", expectedRevision, name, birthDate = "2000-01-15" });
        async Task<string> Created(HttpResponseMessage response)
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(201, (int)response.StatusCode);
            Assert.Equal("draft", body.GetProperty("state").GetString());
            Assert.Equal(1, body.GetProperty("revision").GetInt32());
            var id = body.GetProperty("requestId").GetString()!;
            Assert.Equal(open + "/" + id, response.Headers.Location!.ToString());
            return id;
        }
        int Count() => seed.Set<PrescriptionRequest>().Count();
        var baseline = Count();
        foreach (var role in new[] { "inventory", "manager", "administrator" })
        {
            await Login(role);
            await Refused(await Match(), 403, "accessDenied");
            (await client.PostAsync(session + "/logout", null)).EnsureSuccessStatusCode();
        }
        await Login("counter");
        client.DefaultRequestHeaders.Remove("Origin");
        await Refused(await Match(), 403, "accessDenied");
        client.DefaultRequestHeaders.Add("Origin", origin);
        client.DefaultRequestHeaders.Remove("X-CSRF-Token");
        await Refused(await Match(), 403, "accessDenied");
        await Proof();
        await Refused(await client.PostAsJsonAsync(open, new { customerId = "C001", role = "counter" }), 400, "invalidRequest");
        var request = await Created(await Match());
        var profile = await (await Profile(request)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(26, profile.GetProperty("age").GetInt32());
        Assert.Equal("Example A", profile.GetProperty("allergies").GetProperty("entries")[0].GetString());
        await Refused(await Profile(request, "C002"), 404, "notFound");
        await Refused(await Match("C999"), 403, "matchFailed");
        await Refused(await Profile(request), 403, "accessDenied");
        await Refused(await Match("C003", "Robin Sample", "1988-09-10"), 403, "matchFailed");
        await Refused(await Match("C002"), 403, "matchFailed");
        (await Recheck(request)).EnsureSuccessStatusCode();
        var limited = await Match();
        await Refused(limited, 429, "rateLimited");
        Assert.Equal(TimeSpan.FromSeconds(60), limited.Headers.RetryAfter!.Delta);
        await Refused(await Profile(request), 403, "accessDenied");
        Assert.Equal(baseline + 1, Count());
        (await client.PostAsync(session + "/logout", null)).EnsureSuccessStatusCode();
        await Login("counter");
        await Refused(await Match(), 429, "rateLimited");
        clock.Now = clock.Now.AddMinutes(1);
        await Refused(await Recheck(request, 2), 409, "staleRevision");
        await Refused(await Recheck(request, name: "A. Example"), 403, "matchFailed");
        (await Recheck(request)).EnsureSuccessStatusCode();
        probe.Fail = "profileRead";
        await Refused(await Profile(request), 503, "auditUnavailable");
        probe.Fail = "draftOpened";
        await Refused(await Match(), 503, "auditUnavailable");
        probe.Fail = null;
        Assert.Equal(baseline + 1, Count());
        await Refused(await Profile(request), 403, "accessDenied");
        clock.Now = clock.Now.AddMinutes(1);
        probe.Pause = 1;
        var slow = Match();
        await probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        try { await Refused(await Match("C999"), 403, "matchFailed"); }
        finally { probe.Resume.TrySetResult(); }
        await Refused(await slow, 409, "staleContext");
        Assert.Equal(baseline + 1, Count());
        (await Recheck(request)).EnsureSuccessStatusCode();
        var person = seed.Set<Customer>().Single(x => x.CustomerId == "C001");
        person.FullName = "Alex Corrected";
        await seed.SaveChangesAsync();
        await Refused(await Profile(request), 403, "accessDenied");
        person.FullName = "Alex Example";
        await seed.SaveChangesAsync();
        await Refused(await Profile(request), 403, "accessDenied");
        (await Recheck(request)).EnsureSuccessStatusCode();
        await Choose("K51B", 2);
        await Refused(await Profile(request), 403, "accessDenied");
        await Refused(await Recheck(request), 404, "notFound");
        await Refused(await Match(), 429, "rateLimited");
        clock.Now = clock.Now.AddMinutes(1);
        var empty = await Created(await Match("C004", "Lee Fiction", "1991-02-08"));
        var result = await (await Profile(empty, "C004")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("reviewedEmpty", result.GetProperty("conditions").GetProperty("status").GetString());
        await Refused(await Match(birthDate: "2030-01-01"), 422, "invalidInput");
        await Refused(await Profile(empty, "C004"), 403, "accessDenied");
        await Refused(await Match(name: "   "), 422, "invalidInput");
        await Refused(await Match(birthDate: "2000-02-31"), 422, "invalidInput");
        await Refused(await Match("c001"), 403, "matchFailed");
        (await client.PostAsync(session + "/logout", null)).EnsureSuccessStatusCode();
        clock.Now = clock.Now.AddDays(1);
        await Login("counter");
        (await Recheck(request)).EnsureSuccessStatusCode();
        var birthday = await (await Profile(request)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(27, birthday.GetProperty("age").GetInt32());
        var sameName = await Created(await Match("C002", birthDate: "1995-03-21"));
        await Refused(await Profile(request), 403, "accessDenied");
        var other = await (await Profile(sameName, "C002")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("unknown", other.GetProperty("conditions").GetProperty("status").GetString());
        Assert.Empty(other.GetProperty("allergies").GetProperty("entries").EnumerateArray());
        probe.FailClearance = true;
        await Refused(await Match(), 503, "unavailable");
        await Refused(await Profile(sameName, "C002"), 401, "unauthenticated");
        Assert.True(seed.Set<AuditEvent>().Any(x => x.Reason == "clearanceFailed"));
        Assert.False(seed.Set<SessionEncounter>().Any(x => x.RequestId != null));
        Assert.False(seed.Set<StaffSession>().Any(x => x.RevokedAt == null));
        Assert.True(seed.Set<AuditEvent>().Any(x => x.Reason == "rateLimited" && x.ActorStaffId == "K51counter"));
        Assert.Equal(baseline + 3, Count());
    }
}
