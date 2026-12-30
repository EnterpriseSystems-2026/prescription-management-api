using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.Data.MySqlClient;
using static PrescriptionManagement.Api.Tests.SessionPersistenceTests;

namespace PrescriptionManagement.Api.Tests;

public sealed class SupplyPersistenceTests
{
    private static readonly DateTime Now = new(2027, 1, 15, 10, 0, 0, DateTimeKind.Utc);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now.AddTicks(7));
    }

    private sealed class BreakAudit : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken token = default)
        {
            data.Context!.ChangeTracker.Entries<AuditEvent>().Single().Entity.ActorStaffId = "missing69";
            return ValueTask.FromResult(result);
        }
    }

    [DisposableMySqlFact]
    public void SupplyUpgrade()
    {
        using var db = Open("m");
        Assert.Single(db.Database.GetPendingMigrations());
        var receipts = db.Set<Completion>().Count();
        var lines = db.Set<RequestItem>().Count();
        var units = db.Set<StockBatch>().Sum(x => x.OnHand);
        db.Database.Migrate();
        db.Database.Migrate();
        Assert.Equal(8, db.Database.GetAppliedMigrations().Count());
        Assert.Empty(db.Database.GetPendingMigrations());
        Assert.Empty(db.Set<StockMovement>());
        Assert.Equal(receipts, db.Set<Completion>().Count());
        Assert.Equal(lines, db.Set<RequestItem>().Count());
        Assert.Equal(units, db.Set<StockBatch>().Sum(x => x.OnHand));
    }

    private static Workspace Seed(PrescriptionContext db, string id, int units, string medicine = "M101",
        string owner = "A1", string? product = "pass")
    {
        var staff = owner == "A1" ? "S001" : "S007";
        var session = "session" + id;
        db.AddRange(new StaffSession
        {
            SessionId = session, StaffId = staff, SelectedRole = "counter", LastSeen = Now,
            ExpiresAt = Now.AddHours(1), TicketDigest = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)
        }, new SessionAssignment { SessionId = session, AssignmentId = owner, Role = "counter", StaffId = staff },
        new PrescriptionRequest
        {
            RequestId = id, CustomerId = "C001", OpenedBy = owner, State = "ready",
            Revision = 2, OpenedAt = Now.AddMinutes(-5), UpdatedAt = Now.AddMinutes(-1)
        }, new RequestItem { ItemId = id, RequestId = id, MedicineId = medicine, Units = units },
        new Verification
        {
            RequestId = id, EventId = "match" + id, CheckedBy = owner, CheckedAt = Now.AddMinutes(-2),
            Revision = 2, CheckType = "customerMatch", Outcome = "pass"
        },
        new SessionEncounter
        {
            SessionId = session, ContextVersion = 1, AssignmentId = owner, RequestId = id, RequestRevision = 2,
            VerificationId = "match" + id, IdentityVersion = db.Set<Customer>().Single(x => x.CustomerId == "C001").IdentityVersion
        });
        if (product != null)
            db.Add(new Verification
            {
                RequestId = id, EventId = "dob" + id, CheckedBy = owner, CheckedAt = Now.AddMinutes(-1),
                Revision = 2, CheckType = "productDob", Outcome = product
            });
        db.SaveChanges();
        return new(session, staff, 1, "counter", ["A"]);
    }

    private static async Task<SupplyResult> Write(PrescriptionContext db, Workspace workspace, string id)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT staff_id FROM staff WHERE staff_id={workspace.StaffId} FOR SHARE");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT session_id FROM staff_sessions WHERE session_id={workspace.SessionId} FOR UPDATE");
        return await new SupplyStore(db, new Clock()).Supply(workspace, workspace.StaffId == "S001" ? "A1" : "A2",
            id, 2, default);
    }

    private static async Task<SupplyResult> Commit(Workspace workspace, string id)
    {
        using var db = Open("r");
        using var tx = db.Database.BeginTransaction(IsolationLevel.ReadCommitted);
        var result = await Write(db, workspace, id);
        tx.Commit();
        return result;
    }

    [DisposableMySqlFact]
    public async Task AtomicSupplyRoundTrip()
    {
        using var seed = Open("m");
        using var observer = Open("m");
        int Balance(string batch) => observer.Set<StockBatch>().AsNoTracking().Single(x => x.BatchId == batch).OnHand;
        int History() => (from item in observer.Set<RequestItem>()
                          join c in observer.Set<Completion>() on item.RequestId equals c.RequestId
                          select item.ItemId).Count();
        var initial = History();
        var split = Seed(seed, "split69", 5);
        var missing = Seed(seed, "missing69", 1, product: null);
        Assert.Equal(SupplyStatus.Denied, (await Commit(missing, "missing69")).Status);
        Assert.Equal(SupplyStatus.Denied, (await Commit(split with { Stores = ["B"] }, "split69")).Status);
        Assert.Equal(SupplyStatus.Shortage, (await Commit(Seed(seed, "short69", 11), "short69")).Status);

        // Fail the mandatory event and separately abandon a fully flushed transaction.
        using (var broken = Open("r", new BreakAudit()))
        using (var tx = broken.Database.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => Write(broken, split, "split69"));
            Assert.Equal(1452, Assert.IsType<MySqlException>(error.InnerException).Number);
            tx.Rollback();
        }
        using (var interrupted = Open("r"))
        using (var tx = interrupted.Database.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            Assert.Equal(SupplyStatus.Completed, (await Write(interrupted, split, "split69")).Status);
            Assert.Equal(0, interrupted.Set<StockBatch>().Single(x => x.BatchId == "A1").OnHand);
            Assert.Equal(4, Balance("A1"));
            tx.Rollback();
        }
        Assert.Equal((4, 6, 24), (Balance("A1"), Balance("A2"), Balance("B1")));
        Assert.Empty(observer.Set<StockMovement>());
        Assert.Equal(initial, History());
        Assert.Null(observer.Set<RequestItem>().AsNoTracking().Single(x => x.ItemId == "split69").UsableAfter);
        Assert.False(observer.Set<AuditEvent>().Any(x => x.Action == "supply"));

        var result = await Commit(split, "split69");
        Assert.Equal(SupplyStatus.Completed, result.Status);
        Assert.Equal((5, 5), (result.Receipt!.Units, result.Receipt.UsableAfter));
        Assert.Equal((5, 0, 5, 24), (Balance("A0"), Balance("A1"), Balance("A2"), Balance("B1")));
        var movements = observer.Set<StockMovement>().Where(x => x.ItemId == "split69").OrderBy(x => x.BatchId).ToArray();
        Assert.Equal(new[] { "A1", "A2" }, movements.Select(x => x.BatchId));
        Assert.Equal(new[] { 4, 1 }, movements.Select(x => x.Units));
        Assert.Equal(initial + 1, History());
        Assert.Null(observer.Set<SessionEncounter>().AsNoTracking().Single(x => x.SessionId == split.SessionId).RequestId);
        Assert.Equal(1644, Assert.Throws<MySqlException>(() => observer.Database.ExecuteSqlRaw(
            "UPDATE request_items SET usable_after=99 WHERE item_id='split69'")).Number);
        Assert.Equal(3819, Assert.Throws<MySqlException>(() => observer.Database.ExecuteSqlRaw(
            "INSERT INTO stock_movements VALUES ('split69','A0',0)")).Number);
        Assert.Equal(1062, Assert.Throws<MySqlException>(() => observer.Database.ExecuteSqlRaw(
            "INSERT INTO stock_movements VALUES ('split69','A1',1)")).Number);

        // A later sale and a catalogue rename cannot change the first receipt.
        var later = Seed(seed, "later69", 1);
        Assert.Equal(4, (await Commit(later, "later69")).Receipt!.UsableAfter);
        seed.Database.ExecuteSqlRaw("UPDATE medicines SET display_name='Renamed M101' WHERE medicine_id='M101'");
        var retry = await Commit(split, "split69");
        Assert.Equal(SupplyStatus.Recovered, retry.Status);
        Assert.Equal(result.Receipt, retry.Receipt);
        Assert.Equal(4, Balance("A2"));
        Assert.Equal(initial + 2, History());
        Assert.Equal(1, observer.Set<AuditEvent>().Count(x => x.Action == "supply" && x.TargetRef == "split69"));

        seed.Add(new StockBatch
        {
            BatchId = "last69", StoreId = "A", MedicineId = "M103", OnHand = 1,
            LotCode = "LAST", ExpiresOn = DateOnly.FromDateTime(Now)
        });
        var first = Seed(seed, "first69", 1, "M103", product: null);
        var second = Seed(seed, "second69", 1, "M103", "A2", null);
        using (var winner = Open("r"))
        using (var tx = winner.Database.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            Assert.Equal(SupplyStatus.Completed, (await Write(winner, first, "first69")).Status);
            // The winner holds only its own request and session. The other
            // Counter can reach the shared batch but cannot allocate around it.
            using (var blocked = Open("r"))
            using (var waiting = blocked.Database.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                blocked.Database.ExecuteSqlRaw("SET SESSION innodb_lock_wait_timeout=1");
                var timeout = await Assert.ThrowsAsync<MySqlException>(() => Write(blocked, second, "second69"));
                Assert.Equal(1205, timeout.Number);
                waiting.Rollback();
            }
            Assert.Equal(1, Balance("last69"));
            var competing = Commit(second, "second69");
            Assert.False(competing.IsCompleted);
            tx.Commit();
            Assert.Equal(SupplyStatus.Shortage, (await competing).Status);
        }
        Assert.Equal(0, Balance("last69"));
        Assert.Equal(24, Balance("B1"));
        Assert.Equal(initial + 3, History());
        Assert.False(observer.Set<Completion>().Any(x => x.RequestId == "second69"));
        Assert.Equal(1, observer.Set<StockMovement>().Count(x => x.BatchId == "last69"));
        Assert.Equal(3, observer.Set<AuditEvent>().Count(x => x.Action == "supply"));
        using var restricted = Open("r");
        Assert.Equal(1142, Assert.Throws<MySqlException>(() => restricted.Database.ExecuteSqlRaw(
            "DELETE FROM stock_movements WHERE FALSE")).Number);
        Assert.Equal(1142, Assert.Throws<MySqlException>(() => restricted.Database.ExecuteSqlRaw(
            "UPDATE completions SET receipt_ref='changed' WHERE FALSE")).Number);
        Assert.Equal(3819, Assert.Throws<MySqlException>(() =>
            observer.GetService<IMigrator>().Migrate("RequestOperationSlot")).Number);
        seed.Database.ExecuteSqlRaw("""
            DELETE FROM staff_sessions WHERE session_id IN
            ('sessionsplit69','sessionlater69','sessionmissing69','sessionshort69','sessionfirst69','sessionsecond69')
            """);
    }
}
