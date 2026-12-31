using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using PrescriptionManagement.Api.Authentication;
using static PrescriptionManagement.Api.Tests.SessionPersistenceTests;

namespace PrescriptionManagement.Api.Tests;

public sealed class SessionApiTests
{
    private const string Path = "/api/v1/session";
    private const string Origin = "https://localhost:7100";
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2027, 1, 15, 9, 12, 43, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Outage : SaveChangesInterceptor
    {
        public bool Fail;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Fail && data.Context!.ChangeTracker.Entries<AuditEvent>().Any())
                throw new DbUpdateException("Simulated writer outage");
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public void ThrottleHasIndependentWindows()
    {
        var clock = new Clock();
        var limiter = new Admission(clock, new());
        for (int i = 0; i < 30; i++) Assert.Equal(0, limiter.Enter(i.ToString(), "source", out _));
        Assert.Equal(60, limiter.Enter("fresh", "source", out _));
        clock.Now = clock.Now.AddMinutes(1);
        Assert.Equal(0, limiter.Enter("fresh", "source", out _));
        for (int i = 0; i < 5; i++) Assert.Equal(0, limiter.Enter("same", i.ToString(), out _));
        Assert.Equal(900, limiter.Enter("same", "elsewhere", out _));
        clock.Now = clock.Now.AddMinutes(15);
        Assert.Equal(0, limiter.Enter("same", "source", out _));
    }

    [Fact]
    public void EarlierSuccessPreservesLaterFailuresAtTheSameInstant()
    {
        var limiter = new Admission(new Clock(), new());
        Assert.Equal(0, limiter.Enter("staff", "source", out var completeFirst));
        for (int i = 0; i < 4; i++) Assert.Equal(0, limiter.Enter("staff", "source", out _));
        completeFirst();
        Assert.Equal(0, limiter.Enter("staff", "source", out _));
        Assert.Equal(900, limiter.Enter("staff", "source", out _));
    }

    [DisposableMySqlFact]
    public async Task SessionHttpRoundTrip()
    {
        await using var seed = Open("m");
        await using var runtime = Open("r");
        var cs = new MySqlConnectionStringBuilder(runtime.Database.GetDbConnection().ConnectionString)
        {
            Password = Environment.GetEnvironmentVariable("PMS_TEST_RUNTIME")
        };
        var clock = new Clock();
        var outage = new Outage();
        var password = Guid.NewGuid().ToString("N");
        StaffAccount Account(string login, string identity, bool enabled = true)
        {
            var account = new StaffAccount
            {
                IdentityRef = identity,
                NormalizedUserName = login,
                Enabled = enabled,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                PasswordHash = ""
            };
            account.PasswordHash = new PasswordHasher<StaffAccount>().HashPassword(account, password);
            return account;
        }
        var valid = Account("S001", "fixture:A");
        seed.AddRange(valid, Account("S010", "fixture:none"), Account("S008", "fixture:disabled", false),
            new Staff { StaffId = "S008", IdentityRef = "fixture:disabled", DisplayName = "Disabled" },
            Account("MISSING", "fixture:unmapped"));
        await seed.SaveChangesAsync();

        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:Pms"] = cs.ConnectionString }));
            b.ConfigureServices(s =>
            {
                s.AddSingleton<TimeProvider>(clock);
                s.AddDbContext<PrescriptionContext>(o => o.AddInterceptors(outage));
            });
        });
        using var client = factory.CreateClient(new() { BaseAddress = new Uri(Origin) });
        client.DefaultRequestHeaders.Add("Origin", Origin);
        async Task<string> Refresh()
        {
            var token = (await client.GetFromJsonAsync<JsonElement>(Path + "/csrf")).GetProperty("token").GetString()!;
            client.DefaultRequestHeaders.Remove("X-CSRF-Token");
            client.DefaultRequestHeaders.Add("X-CSRF-Token", token);
            return token;
        }
        Task<HttpResponseMessage> Login(string username, string? secret = null) =>
            client.PostAsJsonAsync(Path, new { username, password = secret ?? password });
        async Task Check(HttpResponseMessage response, int status, string code)
        {
            Assert.Equal(status, (int)response.StatusCode);
            if (status == 401)
                Assert.Equal("Session realm=\"staff\"", Assert.Single(response.Headers.WwwAuthenticate).ToString());
            else
                Assert.Empty(response.Headers.WwwAuthenticate);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(code, problem.GetProperty("code").GetString());
            Assert.Equal(5, problem.EnumerateObject().Count());
            Assert.DoesNotContain(password, problem.ToString());
        }

        await Check(await Login("S001"), 403, "accessDenied");
        await Refresh();
        client.DefaultRequestHeaders.Remove("Origin");
        client.DefaultRequestHeaders.Add("Origin", "https://localhost:7101");
        await Check(await Login("S001"), 403, "accessDenied");
        client.DefaultRequestHeaders.Remove("Origin");
        client.DefaultRequestHeaders.Add("Origin", Origin);
        await Check(await Login(" "), 422, "invalidInput");
        await Check(await client.PostAsJsonAsync(Path, new { username = "S001", password, role = "manager" }), 400, "invalidRequest");
        foreach (var name in new[] { "unknown", "S008", "missing" })
            await Check(await Login(name), 401, "unauthenticated");
        await Check(await Login("s001", "wrong"), 401, "unauthenticated");
        for (int i = 0; i < 4; i++) await Check(await Login("UNKNOWN"), 401, "unauthenticated");
        var limited = await Login("unknown");
        await Check(limited, 429, "rateLimited");
        Assert.Equal(TimeSpan.FromMinutes(15), limited.Headers.RetryAfter!.Delta);
        Assert.Empty(seed.Set<StaffSession>());
        outage.Fail = true;
        await Check(await Login("S001"), 503, "auditUnavailable");
        Assert.Empty(seed.Set<StaffSession>());
        outage.Fail = false;
        var response = await Login("s001");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("S001", body.GetProperty("staffId").GetString());
        Assert.Empty(body.GetProperty("active").EnumerateArray());
        Assert.Equal(4, body.GetProperty("grants").GetArrayLength());
        Assert.Equal(1, body.GetProperty("contextVersion").GetInt32());
        var cookie = response.Headers.GetValues("Set-Cookie").Single(v => v.StartsWith("__Host-pms="));
        foreach (var flag in new[] { "secure", "httponly", "samesite=lax", "path=/" })
            Assert.Contains(flag, cookie.ToLowerInvariant());
        Assert.DoesNotContain("domain=", cookie.ToLowerInvariant());
        await Check(await client.PostAsync(Path + "/logout", null), 403, "accessDenied");
        await Check(await client.GetAsync("/api/v1/customers"), 403, "accessDenied");
        await Refresh();
        Assert.True((await client.GetAsync(Path)).IsSuccessStatusCode);
        outage.Fail = true;
        await Check(await client.GetAsync(Path), 503, "auditUnavailable");
        Assert.Equal(204, (int)(await client.PostAsync(Path + "/logout", null)).StatusCode);
        outage.Fail = false;
        using var replay = factory.CreateClient(new() { BaseAddress = new Uri(Origin), HandleCookies = false });
        replay.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
        await Check(await replay.GetAsync(Path), 401, "unauthenticated");
        Assert.NotNull(seed.Set<StaffSession>().AsNoTracking().Single().RevokedAt);

        await Refresh();
        var noGrant = await (await Login("S010")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(noGrant.GetProperty("grants").EnumerateArray());
        clock.Now = clock.Now.AddMinutes(14);
        Assert.True((await client.GetAsync(Path)).IsSuccessStatusCode);
        clock.Now = clock.Now.AddMinutes(1);
        await Check(await client.GetAsync(Path), 401, "unauthenticated");
        await Refresh();
        var hard = await Login("S001");
        Assert.True(hard.IsSuccessStatusCode);
        var active = seed.Set<StaffSession>().Single(x => x.RevokedAt == null);
        active.LastSeen = active.ExpiresAt.AddMinutes(-1);
        await seed.SaveChangesAsync();
        clock.Now = clock.Now.AddHours(8);
        await Check(await client.GetAsync(Path), 401, "unauthenticated");
        await Refresh();
        var original = await Login("S001");
        var before = original.Headers.GetValues("Set-Cookie").Single(v => v.StartsWith("__Host-pms="));
        await Refresh();
        var replacement = await Login("S001");
        Assert.True(replacement.IsSuccessStatusCode);
        Assert.DoesNotContain(before, replacement.Headers.GetValues("Set-Cookie"));
        replay.DefaultRequestHeaders.Remove("Cookie");
        replay.DefaultRequestHeaders.Add("Cookie", before.Split(';')[0]);
        await Check(await replay.GetAsync(Path), 401, "unauthenticated");
        await Refresh();
        Assert.Equal(204, (int)(await client.PostAsync(Path + "/logout", null)).StatusCode);
        await Refresh();
        Assert.True((await Login("S001")).IsSuccessStatusCode);
        valid.SecurityStamp = Guid.NewGuid().ToString("N");
        await seed.SaveChangesAsync();
        await Check(await client.GetAsync(Path), 401, "unauthenticated");
        await Refresh();
        Assert.True((await Login("S001")).IsSuccessStatusCode);
        valid.Enabled = false;
        await seed.SaveChangesAsync();
        await Check(await client.GetAsync(Path), 401, "unauthenticated");
        var events = await seed.Set<AuditEvent>().AsNoTracking().ToListAsync();
        Assert.Contains(events, e => e.Action == "login" && e.Outcome == "denied" && e.ActorStaffId == null);
        Assert.DoesNotContain(password, JsonSerializer.Serialize(events));
        Assert.DoesNotContain(cookie.Split(';')[0].Split('=')[1], JsonSerializer.Serialize(events));
    }
}
