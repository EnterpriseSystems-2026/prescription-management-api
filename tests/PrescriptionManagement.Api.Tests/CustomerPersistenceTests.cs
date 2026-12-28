using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using PrescriptionManagement.Api.Persistence;
using static PrescriptionManagement.Api.Tests.SessionPersistenceTests;

namespace PrescriptionManagement.Api.Tests;

public sealed class CustomerPersistenceTests
{
    private static readonly DateTime At = new(2027, 1, 15, 9, 12, 43, DateTimeKind.Utc);

    [Fact]
    public void CustomerSchemaFitsMySql()
    {
        using var db = new DesignTimeFactory().CreateDbContext([]);
        var entities = db.Model.GetEntityTypes();
        foreach (var entity in entities)
        {
            Assert.All(entity.GetIndexes(), x => Assert.InRange(x.GetDatabaseName()!.Length, 1, 64));
            Assert.All(entity.GetForeignKeys(), x => Assert.InRange(x.GetConstraintName()!.Length, 1, 64));
        }
        Assert.True(db.Model.FindEntityType(typeof(Customer))!.FindProperty(nameof(Customer.IdentityVersion))!.IsConcurrencyToken);
        Assert.True(db.Model.FindEntityType(typeof(SessionEncounter))!.FindProperty(nameof(SessionEncounter.LookupGeneration))!.IsConcurrencyToken);
    }

    private static Customer Person(string id, string name, DateOnly date, string address,
        bool active = true, bool reviewed = false) => new()
        {
            CustomerId = id,
            FullName = name,
            BirthDate = date,
            Address = address,
            Registration = active ? "active" : "inactive",
            AllergyReviewedAt = reviewed ? At : null,
            ConditionReviewedAt = reviewed ? At : null,
            HistoryReviewedAt = reviewed ? At : null
        };

    private static void Reject(string user, object row, int number)
    {
        using var db = Open(user);
        db.Add(row);
        var failure = Assert.Throws<DbUpdateException>(() => db.SaveChanges());
        Assert.Equal(number, Assert.IsType<MySqlException>(failure.InnerException).Number);
    }

    private static void Seed()
    {
        using var db = Open("m");
        db.AddRange(
            Person("C001", "Alex Example", new(2000, 1, 15), "14 Example Street, Testford", reviewed: true),
            Person("C002", "Alex Example", new(1995, 3, 21), "22 Example Street, Testford"),
            Person("C003", "Robin Sample", new(1988, 9, 10), "3 Example Street, Testford", active: false),
            Person("C004", "Lee Fiction", new(1991, 2, 8), "4 Example Street, Testford", reviewed: true),
            new Allergy { AllergyId = "AL53", CustomerId = "C001", Substance = "Example A" },
            new CustomerCondition { ConditionId = "CC53", CustomerId = "C001", Description = "Example B" });
        db.SaveChanges();
    }

    private static async Task CheckIdentityVersion()
    {
        using var stale = Open("m");
        var old = stale.Set<Customer>().Single(x => x.CustomerId == "C004");
        using var writer = Open("m");
        var person = writer.Set<Customer>().Single(x => x.CustomerId == "C004");
        person.Address = "Temporary address";
        person.HistoryReviewedAt = At.AddDays(1);
        writer.SaveChanges();
        Assert.Equal(1, person.IdentityVersion);
        person.FullName = "Lee Synthetic";
        person.BirthDate = new(1991, 2, 9);
        await writer.SaveChangesAsync();
        Assert.Equal(2, person.IdentityVersion);
        old.Registration = "inactive";
        Assert.Throws<DbUpdateConcurrencyException>(() => stale.SaveChanges());
        person.FullName = old.FullName;
        person.BirthDate = old.BirthDate;
        person.Address = old.Address;
        person.HistoryReviewedAt = At;
        writer.SaveChanges();
        Assert.Equal(3, person.IdentityVersion);
        using (var tx = writer.Database.BeginTransaction())
        {
            person.Registration = "inactive";
            writer.SaveChanges();
            Assert.Equal(4, person.IdentityVersion);
            tx.Rollback();
        }
        writer.ChangeTracker.Clear();
        Assert.Equal(3, writer.Set<Customer>().Single(x => x.CustomerId == "C004").IdentityVersion);
    }

    private static PrescriptionRequest Draft(string id, string customer = "C001") => new()
    {
        RequestId = id,
        CustomerId = customer,
        OpenedBy = "A1",
        OpenedAt = At,
        UpdatedAt = At
    };

    private static SessionEncounter Binding(int revision = 1) => new()
    {
        SessionId = "session53",
        ContextVersion = 2,
        AssignmentId = "A1",
        RequestId = "R101",
        VerificationId = "V53",
        RequestRevision = revision,
        IdentityVersion = 1
    };

    [DisposableMySqlFact]
    public async Task CustomerPersistenceRoundTrip()
    {
        Seed();
        using var db = Open("r");
        var people = db.Set<Customer>().AsNoTracking();
        Assert.Equal(4, people.Count());
        Assert.Equal(2, people.Count(x => x.FullName == "Alex Example"));
        Assert.Equal(new DateOnly(2000, 1, 15), people.Single(x => x.CustomerId == "C001").BirthDate);
        Assert.Null(people.Single(x => x.CustomerId == "C002").AllergyReviewedAt);
        Assert.Equal("inactive", people.Single(x => x.CustomerId == "C003").Registration);
        Assert.Equal(At, people.Single(x => x.CustomerId == "C004").ConditionReviewedAt);
        Assert.Equal("C001", db.Set<Allergy>().Single().CustomerId);
        Assert.Equal("C001", db.Set<CustomerCondition>().Single().CustomerId);
        Assert.False(people.Any(x => x.CustomerId == "C999" || x.CustomerId == "c001"));
        Reject("m", Person("C001", "Duplicate", new(2000, 1, 15), "Example"), 1062);
        await CheckIdentityVersion();

        Reject("r", Draft("unknown", "C999"), 1452);
        var invalid = Draft("bad");
        invalid.Revision = 0;
        Reject("r", invalid, 3819);
        Assert.Empty(db.Set<PrescriptionRequest>());
        using (var tx = db.Database.BeginTransaction())
        {
            db.Add(Draft("rollback53"));
            db.SaveChanges();
            tx.Rollback();
        }
        db.ChangeTracker.Clear();
        Assert.Empty(db.Set<PrescriptionRequest>());
        var session = new StaffSession
        {
            SessionId = "session53",
            StaffId = "S001",
            ContextVersion = 2,
            SelectedRole = "counter",
            LastSeen = At,
            ExpiresAt = At.AddHours(1),
            TicketDigest = Enumerable.Repeat((byte)53, 32).ToArray()
        };
        db.AddRange(session,
            new SessionAssignment { SessionId = "session53", StaffId = "S001", Role = "counter", AssignmentId = "A1" },
            Draft("R101"), new Verification
            {
                EventId = "V53",
                RequestId = "R101",
                Revision = 1,
                CheckedBy = "A1",
                CheckType = "customerMatch",
                Outcome = "pass",
                CheckedAt = At
            });
        db.SaveChanges();
        var partial = Binding();
        partial.IdentityVersion = null;
        Reject("r", partial, 3819);
        Reject("r", Binding(2), 1452);
        var other = Binding();
        other.AssignmentId = "A2";
        Reject("r", other, 1452);
        var slot = Binding();
        db.Add(slot);
        db.SaveChanges();
        Reject("r", Binding(), 1062);
        slot.LookupGeneration++;
        slot.AssignmentId = slot.VerificationId = slot.RequestId = null;
        slot.IdentityVersion = slot.RequestRevision = null;
        db.SaveChanges();
        // First lookup sees an empty binding. A later attempt supersedes it before it saves.
        using var late = Open("r");
        var earlier = late.Set<SessionEncounter>().Single();
        slot.LookupGeneration++;
        db.SaveChanges();
        var candidate = Binding();
        candidate.LookupGeneration = earlier.LookupGeneration;
        late.Entry(earlier).CurrentValues.SetValues(candidate);
        Assert.Throws<DbUpdateConcurrencyException>(() => late.SaveChanges());
        var cleared = db.Set<SessionEncounter>().AsNoTracking().Single();
        Assert.Equal(3, cleared.LookupGeneration);
        Assert.Null(cleared.RequestId);
        // Let MySQL cascade from the parent. Runtime cannot directly delete an encounter.
        db.ChangeTracker.Clear();
        db.Remove(session);
        db.SaveChanges();
        Assert.Empty(db.Set<SessionEncounter>());
        Assert.Single(db.Set<Verification>());
        Assert.Single(db.Set<PrescriptionRequest>());
    }
}
