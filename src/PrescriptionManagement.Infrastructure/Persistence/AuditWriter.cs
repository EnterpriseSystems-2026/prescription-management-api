using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace PrescriptionManagement.Infrastructure.Persistence;

public sealed class AuditWriter(PrescriptionContext db, TimeProvider clock, ILogger<AuditWriter> log) : IAuditWriter
{
    public async Task<bool> Write(string reference, string action, string outcome, string reason, string? actor,
        string? role = null, string? scopeSnapshot = null)
    {
        db.Add(new AuditEvent
        {
            EventId = Guid.NewGuid().ToString("N"),
            AtUtc = clock.GetUtcNow().UtcDateTime,
            ActorStaffId = actor,
            Action = action,
            Outcome = outcome,
            Reason = reason,
            CorrelationId = reference,
            EffectiveRole = role,
            ScopeSnapshot = scopeSnapshot
        });
        try
        {
            await db.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateException)
        {
            log.LogError("Audit persistence failed. Reconcile {Reference}", reference);
            return false;
        }
    }
}
