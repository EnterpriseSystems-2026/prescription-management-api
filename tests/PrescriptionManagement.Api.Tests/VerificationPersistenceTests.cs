using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using MySql.Data.MySqlClient;
using static PrescriptionManagement.Api.Tests.SessionPersistenceTests;

namespace PrescriptionManagement.Api.Tests;

public sealed class VerificationPersistenceTests
{
    private const string Previous = "20261229093848_StockBatches";
    private const string Conflicts = """
        SELECT COUNT(*) FROM (
            SELECT request_id FROM request_items GROUP BY request_id HAVING COUNT(*) > 1
        ) AS conflicts
        """;

    [DisposableMySqlFact]
    public void OneLineUpgrade()
    {
        using var db = Open("m");
        var migrator = db.GetService<IMigrator>();
        using var check = db.Database.GetDbConnection().CreateCommand();
        check.CommandText = Conflicts;
        long Count() => Convert.ToInt64(check.ExecuteScalar());
        string Lines() => JsonSerializer.Serialize(db.Set<RequestItem>().AsNoTracking().OrderBy(x => x.ItemId).ToArray());
        // Rehearse before the first HTTP rematch consumes an operation generation.
        // The rollback guard must never be disabled or reset for this test.
        db.AddRange(new Medicine { MedicineId = "U65A", DisplayName = "Upgrade A", DobCheck = false },
            new Medicine { MedicineId = "U65B", DisplayName = "Upgrade B", DobCheck = false },
            new RequestItem { ItemId = "base65", RequestId = "R101", MedicineId = "U65A", Units = 1 });
        db.SaveChanges();
        db.ChangeTracker.Clear();
        var before = Lines();
        var history = db.Database.GetAppliedMigrations().ToArray();
        migrator.Migrate(Previous);
        Assert.Equal(history[..^2], db.Database.GetAppliedMigrations());
        Assert.Equal(before, Lines());

        // Rehearse the legacy conflict, then deliberately bypass the operator
        // check to prove that a concurrent duplicate cannot cause a partial swap.
        db.Database.ExecuteSqlRaw("""
            INSERT INTO request_items(item_id, request_id, medicine_id, units)
            VALUES ('legacy65','R101','U65B',1)
            """);
        Assert.Equal(1, Count());
        var conflicting = Lines();
        Assert.Equal(1062, Assert.Throws<MySqlException>(() => migrator.Migrate("RequestOperationSlot")).Number);
        Assert.Equal(conflicting, Lines());
        Assert.Equal(history[..^2], db.Database.GetAppliedMigrations());
        // Remove only the synthetic row introduced by this test.
        Assert.Equal(1, db.Database.ExecuteSqlRaw("DELETE FROM request_items WHERE item_id='legacy65'"));
        Assert.Equal(0, Count());
        migrator.Migrate("RequestOperationSlot");
        migrator.Migrate("RequestOperationSlot");
        Assert.Equal(before, Lines());
        Assert.Equal(history, db.Database.GetAppliedMigrations());
        Assert.Equal(1062, Assert.Throws<MySqlException>(() => db.Database.ExecuteSqlRaw("""
            INSERT INTO request_items(item_id, request_id, medicine_id, units)
            VALUES ('second65','R101','U65B',1)
            """)).Number);
        Assert.Equal(1, db.Database.ExecuteSqlRaw("DELETE FROM request_items WHERE item_id='base65'"));
        Assert.Equal(2, db.Database.ExecuteSqlRaw("DELETE FROM medicines WHERE medicine_id IN ('U65A','U65B')"));
    }

    private static readonly DateTime At = new(2027, 1, 15, 9, 12, 43, DateTimeKind.Utc);

    private static PrescriptionRequest Request(string id, string state = "pendingId", int revision = 2) => new()
    {
        RequestId = id, OpenedBy = "A1", CustomerId = "C001",
        State = state, Revision = revision, OpenedAt = At, UpdatedAt = At
    };

    private static Verification Evidence(string id, string request, string outcome,
        string type = "productDob", int revision = 2) => new()
    {
        EventId = id, RequestId = request, Revision = revision, CheckedBy = "A1",
        CheckedAt = At, CheckType = type, Outcome = outcome
    };

    private static void CheckGrants(PrescriptionContext db)
    {
        using var command = db.Database.GetDbConnection().CreateCommand();
        foreach (var sql in new[]
        {
            "UPDATE prescription_requests SET opened_by='A2' WHERE FALSE",
            "UPDATE prescription_requests SET customer_id='C002' WHERE FALSE",
            "DELETE FROM prescription_requests WHERE FALSE",
            "UPDATE request_items SET request_id='R101' WHERE FALSE",
            "UPDATE request_items SET item_id='new' WHERE FALSE",
            "UPDATE request_items SET medicine_name_snapshot='copy', usable_after=1 WHERE FALSE",
            "INSERT INTO request_items(item_id,request_id,medicine_id,units,usable_after,medicine_name_snapshot) VALUES ('x','R101','M101',1,0,'copy')",
            "DELETE FROM request_items WHERE FALSE",
            "UPDATE verifications SET outcome='pass' WHERE FALSE",
            "DELETE FROM verifications WHERE FALSE",
            "SELECT * FROM audit_events LIMIT 0",
            "UPDATE audit_events SET reason='changed' WHERE FALSE",
            "DELETE FROM audit_events WHERE FALSE",
            "DELETE FROM session_encounters WHERE FALSE",
            "UPDATE customers SET registration='inactive' WHERE FALSE",
            "UPDATE medicines SET dob_check=0 WHERE FALSE",
            "UPDATE stock_batches SET on_hand=1 WHERE FALSE",
            "DELETE FROM stock_batches WHERE FALSE",
            "INSERT INTO stock_batches(batch_id) VALUES ('illegal')",
            "INSERT INTO completions(request_id) VALUES ('illegal')"
        })
        {
            command.CommandText = sql;
            Assert.Contains(Assert.Throws<MySqlException>(() => command.ExecuteNonQuery()).Number, new[] { 1142, 1143 });
        }
    }

    private static string Stock(PrescriptionContext db) =>
        JsonSerializer.Serialize(db.Set<StockBatch>().AsNoTracking().OrderBy(x => x.BatchId).ToArray());

    private static AuditWriter Audit(PrescriptionContext db) =>
        new(db, TimeProvider.System, NullLogger<AuditWriter>.Instance);

    [DisposableMySqlFact]
    public async Task VerificationIntegrity()
    {
        using var db = Open("r");
        using var inspect = Open("m");
        CheckGrants(db);
        var stock = Stock(db);
        var completed = db.Set<Completion>().Count();
        db.AddRange(Request("R65", "draft", 1), Evidence("manual65", "R65", "pass", "customerMatch", 1),
            new StaffSession
            {
                SessionId = "session65", StaffId = "S001", SelectedRole = "counter", ContextVersion = 2,
                LastSeen = At, ExpiresAt = At.AddHours(1), TicketDigest = Enumerable.Repeat((byte)65, 32).ToArray()
            },
            new SessionAssignment { SessionId = "session65", AssignmentId = "A1", StaffId = "S001", Role = "counter" });
        db.SaveChanges();
        var slot = new SessionEncounter
        {
            SessionId = "session65", ContextVersion = 2, AssignmentId = "A1", RequestId = "R65",
            RequestRevision = 1, IdentityVersion = db.Set<Customer>().Single(x => x.CustomerId == "C001").IdentityVersion, VerificationId = "manual65"
        };
        db.Add(slot);
        db.SaveChanges();

        // Exercise the storage boundary only. No Counter operation or HTTP handler.
        using (var tx = db.Database.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            db.Database.ExecuteSqlRaw("SELECT staff_id FROM staff WHERE staff_id='S001' FOR SHARE");
            db.Database.ExecuteSqlRaw("SELECT session_id FROM staff_sessions WHERE session_id='session65' FOR UPDATE");
            var request = await db.LockRequestForUpdate("R65", default);
            Assert.Equal((1, "draft", "A1"), (request!.Revision, request.State, request.OpenedBy));
            Assert.True(db.Set<Verification>().Any(x => x.EventId == slot.VerificationId && x.RequestId == "R65" &&
                x.Revision == 1 && x.CheckedBy == slot.AssignmentId && x.CheckType == "customerMatch" && x.Outcome == "pass"));
            var customer = db.Set<Customer>().FromSqlRaw("SELECT * FROM customers WHERE customer_id='C001' FOR SHARE")
                .AsNoTracking().ToList().Single();
            Assert.Equal((request.CustomerId, slot.IdentityVersion, "active"),
                (customer.CustomerId, (long?)customer.IdentityVersion, customer.Registration));
            Assert.True(db.Set<Medicine>().FromSqlRaw("SELECT * FROM medicines WHERE medicine_id='M101' FOR SHARE")
                .AsNoTracking().ToList().Single().DobCheck);
            // EF's full insert includes the protected snapshot columns.
            db.Database.ExecuteSqlRaw("INSERT INTO request_items(item_id,request_id,medicine_id,units) VALUES ('I65','R65','M101',1)");
            Assert.Equal(1, db.Database.ExecuteSqlRaw("""
                UPDATE prescription_requests SET revision=2,state='pendingId',updated_at='2027-01-15 09:12:44'
                WHERE request_id='R65' AND revision=1 AND state='draft'
                """));
            db.Add(Evidence("derived65", "R65", "pass", "customerMatch"));
            slot.RequestRevision = 2;
            slot.VerificationId = "derived65";
            Assert.True(await Audit(db).Write("derived65", "customerMatch", "success", "serverRevalidation",
                "S001", "counter", JsonSerializer.Serialize(new { sourceEventId = "manual65" })));
            tx.Commit();
        }
        var trace = inspect.Set<AuditEvent>().Single(x => x.CorrelationId == "derived65");
        Assert.Equal("serverRevalidation", trace.Reason);
        Assert.Equal("manual65", JsonSerializer.Deserialize<Dictionary<string, string>>(trace.ScopeSnapshot!)!["sourceEventId"]);
        Assert.False(db.Set<Verification>().Any(x => x.RequestId == "R65" && x.CheckType == "productDob"));
        Assert.Equal(3819, Assert.Throws<MySqlException>(() => db.Database.ExecuteSqlRaw("""
            INSERT INTO verifications(event_id,request_id,revision,checked_by,checked_at,check_type,outcome)
            VALUES ('bad65','R65',2,'A1',UTC_TIMESTAMP(6),'productDob','override')
            """)).Number);

        // A failed audit must roll back a flushed binding change, line and event.
        using (var tx = db.Database.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            slot.Clear();
            db.Add(Evidence("lost65", "R65", "pass"));
            db.Database.ExecuteSqlRaw("UPDATE request_items SET units=2 WHERE request_id='R65'");
            db.SaveChanges();
            Assert.False(await Audit(db).Write("lost65", "productDob", "success", "pass", "missingStaff"));
            tx.Rollback();
        }
        db.ChangeTracker.Clear();
        Assert.False(inspect.Set<Verification>().Any(x => x.EventId == "lost65"));
        Assert.Equal(1, db.Set<RequestItem>().Single(x => x.RequestId == "R65").Units);
        slot = db.Set<SessionEncounter>().Single(x => x.SessionId == "session65");
        Assert.Equal("derived65", slot.VerificationId);
        // Compare the live catalogue flag with the same item in another transaction.
        using (var change = inspect.Database.BeginTransaction())
        {
            inspect.Database.ExecuteSqlRaw("UPDATE medicines SET dob_check=0 WHERE medicine_id='M101'");
            Assert.False(inspect.Set<Medicine>().AsNoTracking().Single(x => x.MedicineId == "M101").DobCheck);
            change.Rollback();
        }
        Assert.True(db.Set<Medicine>().AsNoTracking().Single(x => x.MedicineId == "M101").DobCheck);
        foreach (var outcome in new[] { "fail", "unavailable" })
        {
            var id = outcome == "fail" ? "R65" : "R65U";
            using var tx = db.Database.BeginTransaction(IsolationLevel.ReadCommitted);
            if (id == "R65U")
            {
                db.Add(Request(id));
                db.SaveChanges();
                db.Database.ExecuteSqlRaw("INSERT INTO request_items(item_id,request_id,medicine_id,units) VALUES ('I65U','R65U','M101',1)");
            }
            Assert.Equal("pendingId", (await db.LockRequestForUpdate(id, default))!.State);
            Assert.Equal(1, db.Database.ExecuteSqlInterpolated($"""
                UPDATE prescription_requests SET state='refused' WHERE request_id={id} AND state='pendingId' AND revision=2
                """));
            db.Add(Evidence(id + "event", id, outcome));
            slot.Clear();
            Assert.True(await Audit(db).Write(id + "event", "productDob", "denied", outcome, "S001", "counter"));
            tx.Commit();
            var refused = inspect.Set<Verification>().Single(x => x.EventId == id + "event");
            Assert.Equal((id, 2, "A1", At, outcome), (refused.RequestId, refused.Revision, refused.CheckedBy,
                refused.CheckedAt, refused.Outcome));
            Assert.Equal("refused", inspect.Set<PrescriptionRequest>().Single(x => x.RequestId == id).State);
            Assert.True(inspect.Set<AuditEvent>().Any(x => x.CorrelationId == refused.EventId && x.Reason == outcome));
            Assert.Null(inspect.Set<SessionEncounter>().AsNoTracking().Single(x => x.SessionId == "session65").RequestId);
        }
        db.ChangeTracker.Clear();
        db.Remove(db.Set<StaffSession>().Single(x => x.SessionId == "session65"));
        db.SaveChanges();
        Assert.Equal(stock, Stock(db));
        Assert.Equal(completed, db.Set<Completion>().Count());
    }

    // Storage probes use independent runtime connections, with the first
    // transaction holding the lock before a contender attempts the same row.
    private static async Task<bool> Change(PrescriptionContext db, string id, string action, string eventId)
    {
        var row = await db.LockRequestForUpdate(id, default);
        if (row!.Revision != 2 || row.State != "pendingId")
        {
            Assert.True(await Audit(db).Write(eventId, "verificationProbe", "denied", "stale", "S001"));
            return false;
        }
        if (action == "edit")
        {
            Assert.Equal(1, db.Database.ExecuteSqlInterpolated($"""
                UPDATE request_items SET units=2 WHERE request_id={id}
                """));
            Assert.Equal(1, db.Database.ExecuteSqlInterpolated($"""
                UPDATE prescription_requests SET state='draft',revision=revision+1
                WHERE request_id={id} AND revision=2 AND state='pendingId'
                """));
        }
        else
        {
            string state = action == "pass" ? "ready" : "refused";
            Assert.Equal(1, db.Database.ExecuteSqlInterpolated($"""
                UPDATE prescription_requests SET state={state}
                WHERE request_id={id} AND revision=2 AND state='pendingId'
                """));
            db.Add(Evidence(eventId, id, action));
        }
        Assert.True(await Audit(db).Write(eventId, "verificationProbe", "success", action, "S001"));
        return true;
    }

    [DisposableMySqlFact]
    public async Task VerificationConcurrency()
    {
        using var first = Open("r");
        using var other = Open("r");
        using var observer = Open("m");
        var stock = Stock(first);
        var completed = first.Set<Completion>().Count();
        await Assert.ThrowsAsync<InvalidOperationException>(() => first.LockRequestForUpdate("R65", default));
        first.Database.ExecuteSqlRaw("SET SESSION innodb_lock_wait_timeout=5");
        other.Database.ExecuteSqlRaw("SET SESSION innodb_lock_wait_timeout=5");
        await CompetingLines(first, other);
        foreach (var (id, winner, loser) in new[]
        {
            ("race1", "pass", "pass"), ("race2", "fail", "pass"),
            ("race3", "edit", "edit"), ("race4", "edit", "pass")
        })
        {
            first.Add(Request(id));
            first.SaveChanges();
            first.Database.ExecuteSqlInterpolated($"""
                INSERT INTO request_items(item_id,request_id,medicine_id,units) VALUES ({id},{id},'M101',1)
                """);
            using var a = first.Database.BeginTransaction(IsolationLevel.ReadCommitted);
            using var b = other.Database.BeginTransaction(IsolationLevel.ReadCommitted);
            Assert.True(await Change(first, id, winner, id + "A"));
            // An ordinary status read still sees pending while the writer is unresolved.
            Assert.Equal("pendingId", other.Set<PrescriptionRequest>().Single(x => x.RequestId == id).State);
            var waiting = Change(other, id, loser, id + "B");
            Assert.False(waiting.IsCompleted);
            a.Commit();
            Assert.False(await waiting);
            b.Commit();
            Assert.True(observer.Set<AuditEvent>().Any(x => x.CorrelationId == id + "B" && x.Outcome == "denied"));
            var events = observer.Set<Verification>().Where(x => x.RequestId == id).ToArray();
            var result = observer.Set<PrescriptionRequest>().AsNoTracking().Single(x => x.RequestId == id);
            if (winner == "edit")
            {
                Assert.Empty(events);
                Assert.Equal((3, "draft"), (result.Revision, result.State));
            }
            else
            {
                Assert.Equal(winner, Assert.Single(events).Outcome);
                Assert.Equal((2, winner == "pass" ? "ready" : "refused"), (result.Revision, result.State));
            }
        }

        // After pass, exercise both quantity and medicine changes. The same
        // item survives and no old pass qualifies for the current revision.
        using (var edit = first.Database.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            var row = await first.LockRequestForUpdate("race1", default);
            Assert.Equal("ready", row!.State);
            Assert.Equal(1, first.Database.ExecuteSqlRaw("UPDATE request_items SET units=2,medicine_id='M102' WHERE request_id='race1'"));
            Assert.Equal(1, first.Database.ExecuteSqlRaw("""
                UPDATE prescription_requests SET revision=3,state='draft'
                WHERE request_id='race1' AND revision=2 AND state='ready'
                """));
            edit.Commit();
        }
        var item = observer.Set<RequestItem>().Single(x => x.RequestId == "race1");
        Assert.Equal(("race1", 2, "M102"), (item.ItemId, item.Units, item.MedicineId));
        Assert.Null(item.UsableAfter);
        Assert.Null(item.MedicineNameSnapshot);
        Assert.False(observer.Set<Medicine>().Single(x => x.MedicineId == item.MedicineId).DobCheck);
        Assert.Equal(2, observer.Set<Verification>().Single(x => x.RequestId == "race1").Revision);
        Assert.False((from v in observer.Set<Verification>()
                      join r in observer.Set<PrescriptionRequest>() on v.RequestId equals r.RequestId
                      where r.RequestId == "race1" && r.Revision == v.Revision && v.Outcome == "pass"
                      select v).Any());

        // A timeout proves uncertainty, never rollback. Explicitly roll back
        // the contender, then verify the original writer's actual rollback.
        other.Database.ExecuteSqlRaw("SET SESSION innodb_lock_wait_timeout=1");
        using (var writer = first.Database.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            await first.LockRequestForUpdate("race3", default);
            first.Database.ExecuteSqlRaw("UPDATE prescription_requests SET state='cancelled' WHERE request_id='race3'");
            using var contender = other.Database.BeginTransaction(IsolationLevel.ReadCommitted);
            other.Database.ExecuteSqlRaw("UPDATE request_items SET units=4 WHERE request_id='race4'");
            var error = await Assert.ThrowsAsync<MySqlException>(() => other.LockRequestForUpdate("race3", default));
            Assert.Equal(1205, error.Number);
            contender.Rollback();
            writer.Rollback();
        }
        Assert.Equal(2, observer.Set<RequestItem>().Single(x => x.RequestId == "race4").Units);
        using (var resolved = other.Database.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            Assert.Equal("draft", (await other.LockRequestForUpdate("race3", default))!.State);
            resolved.Commit();
        }
        other.Database.ExecuteSqlRaw("SET SESSION innodb_lock_wait_timeout=5");
        await DelayedWriter(first, other);
        await Deadlock(first, other);
        Assert.Equal(2, observer.Set<PrescriptionRequest>().Count(x =>
            (x.RequestId == "race3" || x.RequestId == "race4") && x.State == "draft"));
        Assert.Equal(stock, Stock(observer));
        Assert.Equal(completed, observer.Set<Completion>().Count());
    }

    private static async Task CompetingLines(PrescriptionContext first, PrescriptionContext other)
    {
        first.Add(Request("key65", "draft", 1));
        first.SaveChanges();
        using var a = first.Database.BeginTransaction(IsolationLevel.ReadCommitted);
        using var b = other.Database.BeginTransaction(IsolationLevel.ReadCommitted);
        first.Database.ExecuteSqlRaw("""
            INSERT INTO request_items(item_id,request_id,medicine_id,units) VALUES ('keyA','key65','M101',1)
            """);
        var second = other.Database.ExecuteSqlRawAsync("""
            INSERT INTO request_items(item_id,request_id,medicine_id,units) VALUES ('keyB','key65','M102',1)
            """);
        Assert.False(second.IsCompleted);
        a.Commit();
        Assert.Equal(1062, (await Assert.ThrowsAsync<MySqlException>(() => second)).Number);
        b.Rollback();
        Assert.Equal("keyA", first.Set<RequestItem>().Single(x => x.RequestId == "key65").ItemId);
    }

    // A status check can win the lock before an already-started transaction.
    // Even a locked unchanged row is not proof that a previous attempt failed.
    private static async Task DelayedWriter(PrescriptionContext writer, PrescriptionContext reader)
    {
        using var delayed = writer.Database.BeginTransaction(IsolationLevel.ReadCommitted);
        writer.Database.ExecuteSqlRaw("SELECT staff_id FROM staff WHERE staff_id='S001' FOR SHARE");
        using (var status = reader.Database.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            Assert.Equal("draft", (await reader.LockRequestForUpdate("race3", default))!.State);
            status.Commit();
        }
        Assert.Equal("draft", (await writer.LockRequestForUpdate("race3", default))!.State);
        Assert.Equal(1, writer.Database.ExecuteSqlRaw("""
            UPDATE prescription_requests SET state='cancelled'
            WHERE request_id='race3' AND revision=3 AND state='draft'
            """));
        delayed.Rollback();
    }

    private static async Task Deadlock(PrescriptionContext first, PrescriptionContext other)
    {
        // Deliberately invert order on two synthetic requests to force a victim.
        using var a = first.Database.BeginTransaction(IsolationLevel.ReadCommitted);
        using var b = other.Database.BeginTransaction(IsolationLevel.ReadCommitted);
        first.Database.ExecuteSqlRaw("UPDATE prescription_requests SET state='cancelled' WHERE request_id='race3'");
        other.Database.ExecuteSqlRaw("UPDATE prescription_requests SET state='cancelled' WHERE request_id='race4'");
        var error = await Assert.ThrowsAsync<MySqlException>(() => Task.WhenAll(
            first.LockRequestForUpdate("race4", default), other.LockRequestForUpdate("race3", default)));
        Assert.Equal(1213, error.Number);
        // Disposing both uncommitted transactions rolls back the survivor too.
    }

    [Fact]
    public async Task RequestOperationSlotValidatesInputBeforeDatabaseAccess()
    {
        using var db = new DesignTimeFactory().CreateDbContext([]);
        var store = new RequestOperationStore(db, TimeProvider.System,
            (_, _) => Task.FromResult<OperationAuthority?>(new("S001", "A1")));
        var id = Guid.NewGuid();
        await Assert.ThrowsAsync<ArgumentException>(() => store.Reserve(new("R65", Guid.Empty, 0, 1, "draft", "A1")));
        await Assert.ThrowsAsync<ArgumentException>(() => store.Reserve(new("R65", id, -2, 1, "draft", "A1")));
        await Assert.ThrowsAsync<ArgumentException>(() => store.Reserve(new("R65", id, 1, 1, "draft", "A1")));
        await Assert.ThrowsAsync<ArgumentException>(() => store.Reserve(new("R65", id, long.MaxValue - 1, 1, "draft", "A1")));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.Complete(new("R65", id, 0, 1, "draft", "A1"), null!));
        db.Attach(Request("R65", "draft", 1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.Reserve(new("R65", id, 0, 1, "draft", "A1")));
    }

    private static RequestOperationStore SlotStore(PrescriptionContext db, OperationAuthority? authority) =>
        new(db, TimeProvider.System, (ctx, _) =>
        {
            if (authority != null)
                ctx.Database.ExecuteSqlInterpolated($"SELECT staff_id FROM staff WHERE staff_id={authority.StaffId} FOR SHARE");
            return Task.FromResult(authority);
        });

    [DisposableMySqlFact]
    public async Task RequestOperationSlotRoundTrip()
    {
        using var setup = Open("r");
        using var observer = Open("m");
        var stock = Stock(observer);
        var completed = observer.Set<Completion>().Count();

        setup.Add(Request("slot65", "pendingId", 2));
        setup.SaveChanges();
        setup.Database.ExecuteSqlRaw("INSERT INTO request_items(item_id,request_id,medicine_id,units) VALUES ('slot65','slot65','M101',1)");

        var auth = new OperationAuthority("S001", "A1");

        // 1. Authority denial leaves the slot untouched.
        var deniedId = Guid.NewGuid();
        using (var db = Open("r"))
            Assert.Equal(OperationResult.Denied, await SlotStore(db, null).Reserve(new("slot65", deniedId, 0, 2, "pendingId", "A1")));
        using (var db = Open("r"))
            Assert.Equal(OperationResult.Denied, await SlotStore(db, new("S001", "A2")).Reserve(new("slot65", deniedId, 0, 2, "pendingId", "A1")));

        // 2. Normal lifecycle: Reserve -> Pending to contender -> Complete -> Inspect returns Committed.
        var op1 = Guid.NewGuid();
        var attempt1 = new RequestAttempt("slot65", op1, 0, 2, "pendingId", "A1");
        using (var db = Open("r"))
            Assert.Equal(OperationResult.Reserved, await SlotStore(db, auth).Reserve(attempt1));
        using (var db = Open("r"))
            Assert.Equal(OperationResult.Pending, await SlotStore(db, auth).Inspect(attempt1));
        using (var db = Open("r"))
            Assert.Equal(OperationResult.Pending, await SlotStore(db, auth).Reserve(new("slot65", Guid.NewGuid(), 0, 2, "pendingId", "A1")));

        using (var db = Open("r"))
        {
            Assert.Equal(OperationResult.Committed, await SlotStore(db, auth).Complete(attempt1, (req, _) =>
            {
                req.State = "ready";
                req.UpdatedAt = At.AddSeconds(1);
                db.Add(Evidence("slot65pass", "slot65", "pass"));
                return Task.CompletedTask;
            }));
        }
        // Lost-response reconciliation still sees Committed even after state moved to ready.
        using (var db = Open("r"))
            Assert.Equal(OperationResult.Committed, await SlotStore(db, auth).Inspect(attempt1));
        Assert.Equal("ready", observer.Set<PrescriptionRequest>().AsNoTracking().Single(x => x.RequestId == "slot65").State);

        // 3. Recovery fences a delayed writer BEFORE it has reserved the slot (gen 2 -> 4).
        var op2 = Guid.NewGuid();
        var delayedBeforeReserve = new RequestAttempt("slot65", op2, 2, 2, "ready", "A1");
        using (var db = Open("r"))
            Assert.Equal(OperationResult.Aborted, await SlotStore(db, auth).Fence(delayedBeforeReserve));
        using (var db = Open("r"))
            Assert.Equal(OperationResult.Aborted, await SlotStore(db, auth).Inspect(delayedBeforeReserve));
        // Delayed writer arrives after recovery fence: blocked from reserving (same or different op ID).
        using (var db = Open("r"))
            Assert.Equal(OperationResult.Aborted, await SlotStore(db, auth).Reserve(delayedBeforeReserve));
        using (var db = Open("r"))
            Assert.Equal(OperationResult.Stale, await SlotStore(db, auth).Reserve(new("slot65", Guid.NewGuid(), 2, 2, "ready", "A1")));

        // 4. Recovery fences an in-flight reserved attempt (gen 4 -> 5 -> 6). Delayed Complete must not apply.
        var op3 = Guid.NewGuid();
        var inFlight = new RequestAttempt("slot65", op3, 4, 2, "ready", "A1");
        using (var db = Open("r"))
            Assert.Equal(OperationResult.Reserved, await SlotStore(db, auth).Reserve(inFlight));
        using (var db = Open("r"))
            Assert.Equal(OperationResult.Aborted, await SlotStore(db, auth).Fence(inFlight));
        var applied = false;
        using (var db = Open("r"))
        {
            Assert.Equal(OperationResult.Aborted, await SlotStore(db, auth).Complete(inFlight, (req, _) =>
            {
                applied = true;
                req.State = "cancelled";
                return Task.CompletedTask;
            }));
        }
        Assert.False(applied);
        Assert.Equal("ready", observer.Set<PrescriptionRequest>().AsNoTracking().Single(x => x.RequestId == "slot65").State);

        // 5. FOR UPDATE NOWAIT returns Pending immediately while another writer holds the row lock.
        using (var holder = Open("r"))
        using (var tx = holder.Database.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            await holder.LockRequestForUpdate("slot65", default);
            using var contender = Open("r");
            Assert.Equal(OperationResult.Pending, await SlotStore(contender, auth).Inspect(new("slot65", Guid.NewGuid(), 6, 2, "ready", "A1")));
            tx.Rollback();
        }

        // 6. Terminal state cannot be reserved.
        setup.Add(Request("slot65term", "refused", 2));
        setup.SaveChanges();
        using (var db = Open("r"))
            Assert.Equal(OperationResult.Stale, await SlotStore(db, auth).Reserve(new("slot65term", Guid.NewGuid(), 0, 2, "refused", "A1")));

        // 7. DB check constraint rejects invalid generation/status parity, and Down() refuses to drop a used fence.
        Assert.Equal(3819, Assert.Throws<MySqlException>(() => observer.Database.ExecuteSqlRaw("""
            UPDATE prescription_requests SET operation_generation=8, operation_status='pending'
            WHERE request_id='slot65'
            """)).Number);
        Assert.Equal(3819, Assert.Throws<MySqlException>(() =>
            observer.GetService<IMigrator>().Migrate("20261229220740_OneLinePerRequest")).Number);

        // 8. Verify audit events recorded for each slot transition and no stock/completion side effects.
        var audits = observer.Set<AuditEvent>().AsNoTracking()
            .Where(x => x.Action == "requestOperation" && x.TargetRef == "slot65")
            .Select(x => x.Reason).ToArray();
        Assert.Equal(5, audits.Length);
        Assert.Equal(2, audits.Count(x => x == "pending"));
        Assert.Equal(1, audits.Count(x => x == "committed"));
        Assert.Equal(2, audits.Count(x => x == "aborted"));
        Assert.Equal(stock, Stock(observer));
        Assert.Equal(completed, observer.Set<Completion>().Count());
    }
}
