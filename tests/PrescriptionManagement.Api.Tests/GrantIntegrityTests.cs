using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using PrescriptionManagement.Api.Authentication;
using PrescriptionManagement.Api.Stock;
using static PrescriptionManagement.Api.Tests.SessionPersistenceTests;

namespace PrescriptionManagement.Api.Tests;

public sealed class GrantIntegrityTests
{
    private const string Owner = "S049";
    private static readonly DateTime Start = new(2027, 1, 15, 9, 0, 0, DateTimeKind.Utc);
    private static byte[] Digest(byte n) => Enumerable.Repeat(n, 32).ToArray();
    private static SelectionKey Key(byte n) => new(Owner, "session49", Digest(n), n);

    private sealed class Clock : TimeProvider
    {
        public DateTime Now = Start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FailAudit : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData data, InterceptionResult<int> result, CancellationToken token = default)
        {
            if (data.Context!.ChangeTracker.Entries<AuditEvent>().Any()) throw new DbUpdateException("Test outage");
            return ValueTask.FromResult(result);
        }
    }

    private static GrantPeriod Period(string id, string role, string? store, int from = 0, int? until = null) =>
        new(id, Owner, role, store, Start.AddMinutes(from), until == null ? null : Start.AddMinutes(until.Value));

    [Fact]
    public async Task RejectUnusableGrantValuesBeforeDatabaseAccess()
    {
        using var db = new DesignTimeFactory().CreateDbContext([]);
        var writer = new GrantMaintenance(db);
        var valid = Period("G-1", "counter", "A");
        foreach (var id in new[] { "bad id", "_prefix", "G\n", new string('x', 65) })
        {
            Assert.False(await writer.AddAsync(valid with { Id = id }));
            Assert.False(await writer.AddAsync(valid with { StaffId = id }));
            Assert.False(await writer.AddAsync(valid with { StoreId = id }));
        }
        Assert.False(await writer.AddAsync(valid with { From = Start.AddTicks(1) }));
        Assert.False(await writer.AddAsync(valid with { From = DateTime.UnixEpoch.AddYears(-1000) }));
    }

    [DisposableMySqlFact]
    public async Task GrantIntegrityRoundTrip()
    {
        await using var admin = Open("m");
        await using var otherAdmin = Open("m");
        admin.Add(new Staff { StaffId = Owner, DisplayName = "Grant fixture", IdentityRef = "fixture:49" });
        await admin.SaveChangesAsync();
        admin.ChangeTracker.Clear();
        var provision = new GrantMaintenance(admin);
        var racing = new GrantMaintenance(otherAdmin);

        Assert.True(await provision.AddAsync(Period("C49", "counter", "A", 0, 10)));
        Assert.False(await provision.AddAsync(Period("cross", "counter", "A", 9, 11)));
        Assert.True(await provision.AddAsync(Period("next", "counter", "A", 10)));
        Assert.True(await provision.AddAsync(Period("CB49", "counter", "B")));
        Assert.True(await provision.AddAsync(Period("MA49", "manager", "A")));
        Assert.True(await provision.AddAsync(Period("MB49", "manager", "B")));
        Assert.True(await provision.AddAsync(Period("org49", "administrator", null)));
        Assert.False(await provision.AddAsync(Period("org2", "administrator", null, 1)));
        Assert.False(await provision.AddAsync(Period("C49", "administrator", null, 1) with { StaffId = "S010" }));
        Assert.True(await provision.AddAsync(Period("foreign49", "inventory", "B") with { StaffId = "S010" }));

        var writes = await Task.WhenAll(
            provision.AddAsync(Period("stock1", "inventory", "A", 1, 6)),
            racing.AddAsync(Period("stock2", "inventory", "A", 2, 7)));
        Assert.Single(writes, x => x);
        Assert.Equal(1, await admin.Set<StaffAssignment>().CountAsync(x => x.StaffId == Owner && x.Role == "inventory"));

        admin.Add(new StaffSession
        {
            SessionId = "session49",
            StaffId = Owner,
            TicketDigest = Digest(1),
            LastSeen = Start,
            ExpiresAt = Start.AddHours(8)
        });
        await admin.SaveChangesAsync();
        admin.ChangeTracker.Clear();
        var clock = new Clock();
        await using var runtime = Open("r");
        await using var rival = Open("r");
        await using var outage = Open("r", new FailAudit());
        GrantSelectionStore Store(PrescriptionContext context) =>
            new(context, clock, NullLogger<AuditWriter>.Instance, new(new EfStockReader(context)),
                new AuditWriter(context, clock, NullLogger<AuditWriter>.Instance));
        var store = Store(runtime);
        var broken = Store(outage);
        async Task CheckState(int version, string role, int links)
        {
            var row = await admin.Set<StaffSession>().AsNoTracking().SingleAsync(x => x.SessionId == "session49");
            Assert.Equal(version, row.ContextVersion);
            Assert.Equal(role, row.SelectedRole);
            Assert.Equal(role == "administrator" ? "org49" : null, row.GrantId);
            Assert.Equal(Start.AddHours(8), row.ExpiresAt);
            Assert.Equal(links, await admin.Set<SessionAssignment>().CountAsync(x => x.SessionId == "session49"));
        }

        foreach (var ids in new string[][] { ["next"], ["C49", "C49"], ["C49", "CB49"],
                     ["org49", "MA49"], ["foreign49"], ["MA49", "C49"], [] })
            Assert.Equal(SelectionResult.Invalid, await store.ReplaceAsync(Key(1), "invalid49", ids, Digest(2)));
        await CheckState(1, "none", 0);
        Assert.Equal(SelectionResult.Changed, await store.ReplaceAsync(Key(1), "start49", ["C49"], Digest(2)));
        Assert.Equal(SelectionResult.Inactive, await store.RevalidateAsync(Key(1), "replay49"));
        Assert.Equal(SelectionResult.Stale, await store.RevalidateAsync(Key(2) with { Version = 1 }, "stale49"));
        clock.Now = Start.AddMinutes(10).AddTicks(-10);
        Assert.Equal(SelectionResult.Current, await store.RevalidateAsync(Key(2), "before49"));
        clock.Now = Start.AddMinutes(10);
        Assert.Equal(SelectionResult.Cleared, await store.RevalidateAsync(Key(2), "end49"));
        await CheckState(3, "none", 0);
        var cleared = Key(2) with { Version = 3 };
        Assert.Equal(SelectionResult.Changed, await store.ReplaceAsync(cleared, "org49", ["org49"], Digest(4)));
        await CheckState(4, "administrator", 0);

        Assert.Equal(SelectionResult.AuditUnavailable,
            await broken.ReplaceAsync(Key(4), "rollback49", ["MA49", "MB49"], Digest(5)));
        await CheckState(4, "administrator", 0);
        Assert.Equal(SelectionResult.Changed,
            await store.ReplaceAsync(Key(4), "pair49", ["MA49", "MB49"], Digest(5)));
        await CheckState(5, "manager", 2);
        Assert.True(await provision.EndAsync(Owner, "MB49", clock.Now));
        Assert.False(await provision.EndAsync(Owner, "MB49", clock.Now.AddMinutes(1)));
        Assert.Equal(SelectionResult.AuditUnavailable, await broken.RevalidateAsync(Key(5), "lost49"));
        await CheckState(6, "none", 0);

        var original = Key(5) with { Version = 6 };
        var results = await Task.WhenAll(
            store.ReplaceAsync(original, "race49a", ["next"], Digest(7)),
            Store(rival).ReplaceAsync(original, "race49b", ["CB49"], Digest(8)));
        Assert.Single(results, x => x == SelectionResult.Changed);
        Assert.Single(results, x => x == SelectionResult.Inactive);
        await CheckState(7, "counter", 1);
        var events = await admin.Set<AuditEvent>().Where(x => x.Action == "workspace").ToListAsync();
        Assert.Single(events, x => x.CorrelationId.StartsWith("race49") && x.Outcome == "changed");
        Assert.DoesNotContain(events, x => x.CorrelationId == "rollback49");
        Assert.Contains(events, x => x.Outcome == "cleared" && x.EffectiveRole == "counter");
        Assert.Contains(events, x => x.Outcome == "denied" && x.ActorStaffId == Owner);
        await runtime.Set<StaffSession>().Where(x => x.SessionId == "session49").ExecuteDeleteAsync();
        Assert.Equal(events.Count, await admin.Set<AuditEvent>().CountAsync(x => x.Action == "workspace"));
    }
}
