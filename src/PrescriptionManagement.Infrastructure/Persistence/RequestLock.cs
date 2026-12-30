using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace PrescriptionManagement.Infrastructure.Persistence;

public sealed partial class PrescriptionContext
{
    // Only the owner executing under the exclusive request lock may pass the pending check.
    internal string? ExecutingOperation { get; set; }

    // Call after staff/session and grant checks, before customer and medicine
    // locks. A tracked instance could hide the winner's state after a wait.
    public async Task<PrescriptionRequest?> LockRequestForUpdate(string requestId, CancellationToken token)
    {
        if (Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Request writes require a READ COMMITTED transaction.");

        var rows = await Set<PrescriptionRequest>()
            .FromSql($"SELECT * FROM prescription_requests WHERE request_id = {requestId} FOR UPDATE")
            .AsNoTracking().ToListAsync(token);
        return rows.SingleOrDefault();
    }
}
