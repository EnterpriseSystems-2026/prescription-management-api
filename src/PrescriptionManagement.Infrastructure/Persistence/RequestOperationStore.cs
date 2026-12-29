using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace PrescriptionManagement.Infrastructure.Persistence;

// Capture once before dispatch. Never refresh a delayed attempt's generation.
public sealed record RequestAttempt(string RequestId, Guid OperationId, long Generation,
    int Revision, string State, string AssignmentId);

public sealed record OperationAuthority(string StaffId, string AssignmentId);
public enum OperationResult { Reserved, Pending, Committed, Aborted, Unknown, Stale, Denied }

// Each call owns one short transaction on a fresh scoped context. The caller's
// authority check must take staff/session locks and revalidate live grants in
// this transaction. Only the completion callback may change business data.
public sealed class RequestOperationStore(PrescriptionContext db, TimeProvider clock,
    Func<PrescriptionContext, CancellationToken, Task<OperationAuthority?>> lockAuthority)
{
    private enum Step { Reserve, Inspect, Commit, Fence }

    public Task<OperationResult> Reserve(RequestAttempt attempt, CancellationToken token = default) =>
        Run(attempt, Step.Reserve, null, token);

    public Task<OperationResult> Inspect(RequestAttempt attempt, CancellationToken token = default) =>
        Run(attempt, Step.Inspect, null, token);

    public Task<OperationResult> Complete(RequestAttempt attempt,
        Func<PrescriptionRequest, CancellationToken, Task> apply, CancellationToken token = default) =>
        Run(attempt, Step.Commit, apply ?? throw new ArgumentNullException(nameof(apply)), token);

    // Explicit reconciliation only. Never invoke from a timeout or a status read.
    public Task<OperationResult> Fence(RequestAttempt attempt, CancellationToken token = default) =>
        Run(attempt, Step.Fence, null, token);

    private async Task<OperationResult> Run(RequestAttempt attempt, Step step,
        Func<PrescriptionRequest, CancellationToken, Task>? apply, CancellationToken token)
    {
        if (attempt.OperationId == Guid.Empty || attempt.Generation < 0 || attempt.Generation % 2 != 0 ||
            attempt.Generation > long.MaxValue - 2)
            throw new ArgumentException("Invalid operation identity or generation.", nameof(attempt));
        if (db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh request operation context.");

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        var actor = await lockAuthority(db, token);
        if (actor == null || actor.AssignmentId != attempt.AssignmentId)
            return OperationResult.Denied;

        PrescriptionRequest? request;
        try
        {
            request = (await db.Set<PrescriptionRequest>().FromSql($"""
                SELECT * FROM prescription_requests WHERE request_id = {attempt.RequestId} FOR UPDATE NOWAIT
                """).AsTracking().ToListAsync(token)).SingleOrDefault();
        }
        catch (MySqlException ex) when (ex.Number is 3572 or 1205)
        {
            return OperationResult.Pending;
        }
        if (request == null || request.OpenedBy != actor.AssignmentId)
            return OperationResult.Denied;

        var entry = db.Entry(request);
        var generation = entry.Property<long>("OperationGeneration");
        var operation = entry.Property<string?>("OperationId");
        var status = entry.Property<string?>("OperationStatus");
        var id = attempt.OperationId.ToString("N");
        var current = generation.CurrentValue;
        var same = operation.CurrentValue == id;

        // A lost response can be reconciled even after the business state changed.
        if (same && current == attempt.Generation + 2)
            return status.CurrentValue switch
            {
                "committed" => OperationResult.Committed,
                "aborted" => OperationResult.Aborted,
                _ => OperationResult.Unknown
            };

        var ownsPending = same && current == attempt.Generation + 1 && status.CurrentValue == "pending";
        if (status.CurrentValue == "pending" && (!ownsPending || step is Step.Reserve or Step.Inspect))
            return OperationResult.Pending;
        if (step == Step.Inspect)
            return OperationResult.Unknown;
        if (request.Revision != attempt.Revision || request.State != attempt.State ||
            request.State is "refused" or "completed" or "cancelled")
            return OperationResult.Stale;

        // Fencing may win before admission. Consuming the same generation in
        // both paths stops the old reservation as well as a delayed completion.
        var available = current == attempt.Generation && !same;
        OperationResult result;
        if (step == Step.Reserve && available)
        {
            status.CurrentValue = "pending";
            generation.CurrentValue = current + 1;
            result = OperationResult.Reserved;
        }
        else if (step == Step.Commit && ownsPending)
        {
            await apply!(request, token);
            status.CurrentValue = "committed";
            generation.CurrentValue = attempt.Generation + 2;
            result = OperationResult.Committed;
        }
        else if (step == Step.Fence && (ownsPending || available))
        {
            status.CurrentValue = "aborted";
            generation.CurrentValue = attempt.Generation + 2;
            result = OperationResult.Aborted;
        }
        else return OperationResult.Stale;

        operation.CurrentValue = id;
        db.Add(new AuditEvent
        {
            EventId = Guid.NewGuid().ToString("N"), AtUtc = clock.GetUtcNow().UtcDateTime,
            ActorStaffId = actor.StaffId, EffectiveRole = "counter", TargetRef = request.RequestId,
            CorrelationId = id, Action = "requestOperation", Outcome = "success", Reason = status.CurrentValue!,
            ScopeSnapshot = JsonSerializer.Serialize(new
            {
                actor.AssignmentId, attempt.Revision, generation = generation.CurrentValue
            })
        });
        await db.SaveChangesAsync(token);
        // A commit exception is indeterminate. Propagate it without replaying or fencing.
        await transaction.CommitAsync(token);
        return result;
    }
}
