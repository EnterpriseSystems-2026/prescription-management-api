using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using static PrescriptionManagement.Api.Tests.SessionPersistenceTests;

namespace PrescriptionManagement.Api.Tests;

public sealed class AuditPersistenceTests
{
    [DisposableMySqlFact]
    public void AuditOrderingRoundTrip()
    {
        using var observer = Open("m");
        using var runtime = Open("r");
        var start = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var tie = start.AddMicroseconds(1);
        var end = start.AddDays(1);

        AuditEvent Event(string id, DateTime time, string action = "auditReview") => new()
        {
            EventId = id, AtUtc = time, Action = action, Outcome = "success",
            Reason = "fixture", CorrelationId = "kan73-" + id
        };

        runtime.AddRange(Event("E739", start), Event("E733", tie), Event("E735", tie),
            Event("E734", tie, "signIn"), Event("E732", tie), Event("E731", tie.AddMicroseconds(1)),
            Event("E730", end));
        runtime.SaveChanges();
        runtime.ChangeTracker.Clear();

        // Each page is a fresh database read. Only the disposable observer can read audit rows.
        AuditEvent[] Page(string? action, AuditEvent? after = null)
        {
            var query = observer.Set<AuditEvent>().AsNoTracking()
                .Where(e => e.AtUtc >= start && e.AtUtc < end);
            if (action != null)
                query = query.Where(e => e.Action == action);
            if (after != null)
                query = query.Where(e => e.AtUtc < after.AtUtc ||
                    (e.AtUtc == after.AtUtc && e.EventId.CompareTo(after.EventId) < 0));
            return query.OrderByDescending(e => e.AtUtc).ThenByDescending(e => e.EventId)
                .Take(2).ToArray();
        }

        var all = Page(null);
        var reviews = Page("auditReview");
        Assert.Equal(["E731", "E735"], all.Select(e => e.EventId));
        Assert.Equal(["E731", "E735"], reviews.Select(e => e.EventId));

        runtime.Add(Event("E736", start.AddSeconds(1)));
        runtime.SaveChanges();
        runtime.ChangeTracker.Clear();

        void Reconcile(string? action, AuditEvent[] first, string[] expected)
        {
            var second = Page(action, first[^1]);
            var third = Page(action, second[^1]);
            Assert.Equal(expected, first.Concat(second).Concat(third).Select(e => e.EventId));
            Assert.Empty(Page(action, third[^1]));
            Assert.Equal(["E736", "E731"], Page(action).Select(e => e.EventId));
        }

        Reconcile(null, all, ["E731", "E735", "E734", "E733", "E732", "E739"]);
        Reconcile("auditReview", reviews, ["E731", "E735", "E733", "E732", "E739"]);

        var target = runtime.Set<AuditEvent>().Where(e => e.EventId == "E735");
        Assert.Equal(1142, Assert.Throws<MySqlException>(() => target.Single()).Number);
        Assert.Equal(1142, Assert.Throws<MySqlException>(() =>
            target.ExecuteUpdate(s => s.SetProperty(e => e.Reason, "changed"))).Number);
        Assert.Equal(1142, Assert.Throws<MySqlException>(() => target.ExecuteDelete()).Number);
        Assert.Equal("fixture", observer.Set<AuditEvent>().Single(e => e.EventId == "E735").Reason);
    }
}
