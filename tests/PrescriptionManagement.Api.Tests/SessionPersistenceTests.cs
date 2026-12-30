using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.Data.MySqlClient;

namespace PrescriptionManagement.Api.Tests;

public sealed class SessionPersistenceTests
{
    private static readonly DateTime Start = new(2027, 1, 15, 9, 12, 43, DateTimeKind.Utc);

    [Fact]
    public void ModelMatchesMigration()
    {
        using var db = new DesignTimeFactory().CreateDbContext([]);
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Contains("20261228081102_SessionPersistence", db.Database.GetMigrations());
    }

    public sealed class DisposableMySqlFactAttribute : FactAttribute
    {
        public DisposableMySqlFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("PMS_TEST_DB") == null)
                Skip = "Requires a fresh disposable MySQL schema and isolated accounts. See README.";
        }
    }

    private static string Required(string key) =>
        Environment.GetEnvironmentVariable("PMS_TEST_" + key) ?? throw new InvalidOperationException(key);

    internal static PrescriptionContext Open(string suffix, params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors)
    {
        var name = Required("DB");
        Assert.Matches(@"\Apmsit[a-f0-9]{16}[ab]\z", name);
        var connection = new MySqlConnectionStringBuilder
        {
            Server = "127.0.0.1",
            Port = uint.Parse(Environment.GetEnvironmentVariable("PMS_TEST_PORT") ?? "3306"),
            Database = name,
            UserID = name + suffix,
            Password = Required(suffix == "m" ? "MIGRATOR" : "RUNTIME"),
            SslMode = MySqlSslMode.VerifyCA,
            SslCa = Required("CA"),
            Pooling = false
        };
        connection["tls-version"] = "TLSv1.3";
        var db = new PrescriptionContext(new DbContextOptionsBuilder<PrescriptionContext>()
            .UseMySQL(connection.ConnectionString).AddInterceptors(interceptors).Options);
        db.Database.OpenConnection();
        using var check = db.Database.GetDbConnection().CreateCommand();
        check.CommandText = "SELECT CONCAT(@@server_uuid, '/', DATABASE(), '/', CURRENT_USER())";
        Assert.Equal($"{Required("UUID")}/{name}/{name}{suffix}@127.0.0.1", check.ExecuteScalar());
        return db;
    }

    [DisposableMySqlFact]
    public void ApplyToEmptySchemaTwice()
    {
        using var db = Open("m");
        using var check = db.Database.GetDbConnection().CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema=DATABASE()";
        Assert.Equal(0L, Convert.ToInt64(check.ExecuteScalar()));
        db.GetService<IMigrator>().Migrate("20261228081102_SessionPersistence");
        Assert.Single(db.Database.GetAppliedMigrations());
        const string previous = "20261228082626_StaffCredentials";
        db.GetService<IMigrator>().Migrate(previous);
        Assert.Equal(9L, Convert.ToInt64(check.ExecuteScalar()));
        db.GetService<IMigrator>().Migrate("20261228222823_CustomerPersistence");
        Assert.Equal(15L, Convert.ToInt64(check.ExecuteScalar()));
        const string history = "20261229003039_MedicationHistory";
        db.GetService<IMigrator>().Migrate(history);
        Assert.Equal(19L, Convert.ToInt64(check.ExecuteScalar()));
        db.GetService<IMigrator>().Migrate("RequestOperationSlot");
        Assert.Equal(7, db.Database.GetAppliedMigrations().Count());
        Assert.Equal(20L, Convert.ToInt64(check.ExecuteScalar()));
        if (Required("DB").EndsWith('a'))
        {
            db.Database.Migrate();
            db.Database.Migrate();
            Assert.Empty(db.Database.GetPendingMigrations());
            Assert.Equal(21L, Convert.ToInt64(check.ExecuteScalar()));
            db.GetService<IMigrator>().Migrate(history);
            Assert.Equal(19L, Convert.ToInt64(check.ExecuteScalar()));
            db.GetService<IMigrator>().Migrate("20261228222823_CustomerPersistence");
            Assert.Equal(15L, Convert.ToInt64(check.ExecuteScalar()));
            db.GetService<IMigrator>().Migrate(previous);
            Assert.Equal(9L, Convert.ToInt64(check.ExecuteScalar()));
            Assert.Equal(2, db.Database.GetAppliedMigrations().Count());
            db.GetService<IMigrator>().Migrate(Migration.InitialDatabase);
            Assert.Empty(db.Database.GetAppliedMigrations());
            Assert.Equal(1L, Convert.ToInt64(check.ExecuteScalar()));
            db.GetService<IMigrator>().Migrate("RequestOperationSlot");
            Assert.Equal(7, db.Database.GetAppliedMigrations().Count());
            Assert.Equal(20L, Convert.ToInt64(check.ExecuteScalar()));
        }
    }

    private static StaffSession Session(string key, byte digest) => new()
    {
        SessionId = key,
        StaffId = "S001",
        LastSeen = Start,
        ExpiresAt = Start.AddHours(8),
        TicketDigest = Enumerable.Repeat(digest, 32).ToArray()
    };

    private static StaffAssignment Assignment(string id, string owner, string store, string role) => new()
    {
        AssignmentId = id,
        StaffId = owner,
        StoreId = store,
        Role = role,
        ActiveFrom = Start,
        ActiveUntil = Start.AddDays(1)
    };

    private static SessionAssignment Select(string id, string role = "counter") => new()
    {
        SessionId = "one",
        StaffId = "S001",
        Role = role,
        AssignmentId = id
    };

    private static AuditEvent Event(string id, string? actor) => new()
    {
        EventId = id,
        ActorStaffId = actor,
        AtUtc = Start,
        Action = "signIn",
        Outcome = actor == null ? "denied" : "success",
        Reason = actor == null ? "invalid" : "verified",
        CorrelationId = "request-" + id
    };

    private static void Reject(object row, int error)
    {
        using var db = Open("r");
        db.Add(row);
        var ex = Assert.Throws<DbUpdateException>(() => db.SaveChanges());
        Assert.Equal(error, Assert.IsType<MySqlException>(ex.InnerException).Number);
    }

    [DisposableMySqlFact]
    public void VerifyRuntimeMappings()
    {
        using var db = Open("r");
        db.AddRange(
            new Staff { StaffId = "S001", IdentityRef = "fixture:A", DisplayName = "Synthetic counter" },
            new Staff { StaffId = "S007", IdentityRef = "fixture:a", DisplayName = "Synthetic second" },
            new Staff { StaffId = "S010", IdentityRef = "fixture:none", DisplayName = "No grants" },
            new Store { StoreId = "A", StoreName = "Alpha", TimeZone = "Europe/London" },
            new Store { StoreId = "B", StoreName = "Beta", TimeZone = "Europe/London" });
        db.SaveChanges();
        db.AddRange(Assignment("A1", "S001", "A", "counter"), Assignment("A2", "S007", "A", "counter"),
            Assignment("B1", "S001", "B", "counter"), Assignment("M1", "S001", "A", "manager"),
            Assignment("M2", "S001", "B", "manager"),
            new OrganisationGrant { GrantId = "G", StaffId = "S007", ActiveFrom = Start });
        db.SaveChanges();
        var assignments = db.Set<StaffAssignment>();
        int Current(DateTime at) => assignments.Count(x => x.ActiveFrom <= at &&
            (x.ActiveUntil == null || at < x.ActiveUntil));
        Assert.Equal(5, Current(Start));
        Assert.Equal(0, Current(Start.AddDays(1)));
        Assert.False(assignments.Any(x => x.StaffId == "S010"));
        Reject(new Staff { StaffId = "other", IdentityRef = "fixture:A", DisplayName = "Duplicate" }, 1062);
        var invalid = Assignment("bad", "S001", "B", "inventory");
        invalid.ActiveUntil = Start;
        Reject(invalid, 3819);
        var foreign = Session("bad", 3);
        foreign.SelectedRole = "administrator";
        foreign.GrantId = "G";
        Reject(foreign, 1452);

        using (var transaction = db.Database.BeginTransaction())
        {
            db.AddRange(Session("one", 1), Event("accepted", "S001"), Event("unknown", null));
            db.SaveChanges();
            transaction.Commit();
        }
        db.ChangeTracker.Clear();
        var session = db.Set<StaffSession>().Single();
        Assert.Equal("none", session.SelectedRole);
        Assert.Equal(1, session.ContextVersion);
        Assert.Equal(Start.AddHours(8), session.ExpiresAt);
        bool LiveAt(DateTime now) => db.Set<StaffSession>().Any(x =>
            x.RevokedAt == null && x.ExpiresAt > now && x.LastSeen > now.AddMinutes(-15));
        Assert.True(LiveAt(Start.AddMinutes(15).AddTicks(-10)));
        Assert.False(LiveAt(Start.AddMinutes(15)));
        session.LastSeen = session.ExpiresAt.AddMinutes(-1);
        db.SaveChanges();
        Assert.True(LiveAt(session.ExpiresAt.AddTicks(-10)));
        Assert.False(LiveAt(session.ExpiresAt));
        var expired = Session("invalid", 2);
        expired.LastSeen = expired.ExpiresAt;
        Reject(expired, 3819);
        Reject(Session("duplicate", 1), 1062);
        Reject(Select("A1"), 1452);
        session.SelectedRole = "counter";
        db.SaveChanges();
        Reject(Select("A2"), 1452);
        Reject(Select("M1", "manager"), 1452);
        db.Add(Select("A1"));
        db.SaveChanges();
        Reject(Select("B1"), 1062);
        db.Set<SessionAssignment>().RemoveRange(db.Set<SessionAssignment>().ToList());
        db.SaveChanges();
        session.SelectedRole = "manager";
        db.SaveChanges();
        db.AddRange(Select("M1", "manager"), Select("M2", "manager"));
        db.SaveChanges();
        Assert.Equal(2, db.Set<SessionAssignment>().Count());

        using var stale = Open("r");
        var old = stale.Set<StaffSession>().Single();
        session.RevokedAt = session.LastSeen.AddSeconds(10);
        db.SaveChanges();
        old.LastSeen = old.LastSeen.AddSeconds(20);
        Assert.Throws<DbUpdateConcurrencyException>(() => stale.SaveChanges());
        db.ChangeTracker.Clear();
        Assert.False(LiveAt(Start.AddHours(8).AddSeconds(-30)));
        db.Remove(db.Set<StaffSession>().Single(x => x.RevokedAt != null));
        db.SaveChanges();
        Assert.Empty(db.Set<SessionAssignment>());
        using var verify = Open("m");
        Assert.Equal(2, verify.Set<AuditEvent>().Count());
        Assert.Null(verify.Set<AuditEvent>().Single(x => x.EventId == "unknown").ActorStaffId);
        Assert.Empty(verify.Set<StaffSession>());

        using (var transaction = db.Database.BeginTransaction())
        {
            db.Add(Session("rollback", 4));
            db.SaveChanges();
            db.Add(Event("accepted", "S001"));
            var error = Assert.Throws<DbUpdateException>(() => db.SaveChanges());
            Assert.Equal(1062, Assert.IsType<MySqlException>(error.InnerException).Number);
            transaction.Rollback();
        }
        Assert.Empty(verify.Set<StaffSession>());
    }
}
