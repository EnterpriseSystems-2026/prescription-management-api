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
    // GrantSelectionStore already holds staff/session locks and owns the commit.
    // Both phases independently revalidate the ticket, workspace and assignment.
    internal static async Task<CounterOutcome> RunCounter(PrescriptionContext db, TimeProvider clock,
        CounterWork work, Workspace workspace, string assignment)
    {
        var command = work.Attempt!;
        var attempt = new RequestAttempt(command.RequestId, command.Id, command.Generation, command.Revision,
            command.State, assignment);
        var actor = new OperationAuthority(workspace.StaffId, assignment);
        var store = new RequestOperationStore(db, clock, (_, _) => Task.FromResult<OperationAuthority?>(actor));
        CounterOutcome? outcome = null;
        async Task Apply(PrescriptionRequest _, CancellationToken token)
        {
            db.ExecutingOperation = command.Id.ToString("N");
            try { outcome = await work.Run(workspace, assignment); }
            finally { db.ExecutingOperation = null; }
        }

        var result = await store.RunLocked(attempt, command.Phase, Apply, actor, default,
            () => outcome?.Success == false);
        if (outcome != null) return outcome;
        // The request is already locked and belongs to the current assignment.
        // A completed confirmation may be read again without another reservation.
        if (command.Phase == AttemptPhase.Reserve && work.RecoverCompleted != null &&
            result is OperationResult.Stale or OperationResult.Committed &&
            db.Set<PrescriptionRequest>().Local.Any(x => x.RequestId == command.RequestId && x.State == "completed"))
            return await work.RecoverCompleted(workspace, assignment);
        if (result == OperationResult.Reserved)
        {
            var admission = await work.Run(workspace, assignment);
            if (!admission.Success)
            {
                // A throttled rematch cleared its encounter but will never reach phase two.
                var stopped = await store.RunLocked(attempt, AttemptPhase.Fence, null, actor, default);
                if (stopped != OperationResult.Aborted) throw new InvalidOperationException("Could not release reservation.");
            }
            return admission;
        }
        if (result == OperationResult.Denied && work.Clearance)
        {
            // Even an out-of-scope customer lookup consumes an attempt and clears prior authority.
            var clearance = await work.Run(workspace, assignment);
            if (!clearance.Success) return clearance;
        }
        if (command.Phase is AttemptPhase.Inspect or AttemptPhase.Fence &&
            result is OperationResult.Committed or OperationResult.Aborted)
            return new(new { operationStatus = result == OperationResult.Committed ? "committed" : "aborted" },
                true, "operationReconciled");
        return new(null, false, result switch
        {
            OperationResult.Pending => "savePending",
            OperationResult.Unknown => "outcomeUnknown",
            OperationResult.Denied => "notFound",
            OperationResult.Stale => "staleRevision",
            _ => "operationResolved"
        });
    }

    public Task<OperationResult> Reserve(RequestAttempt attempt, CancellationToken token = default) =>
        Run(attempt, AttemptPhase.Reserve, null, token);

    public Task<OperationResult> Inspect(RequestAttempt attempt, CancellationToken token = default) =>
        Run(attempt, AttemptPhase.Inspect, null, token);

    public Task<OperationResult> Complete(RequestAttempt attempt,
        Func<PrescriptionRequest, CancellationToken, Task> apply, CancellationToken token = default) =>
        Run(attempt, AttemptPhase.Complete, apply ?? throw new ArgumentNullException(nameof(apply)), token);

    // Explicit reconciliation only. Never invoke from a timeout or a status read.
    public Task<OperationResult> Fence(RequestAttempt attempt, CancellationToken token = default) =>
        Run(attempt, AttemptPhase.Fence, null, token);

    private async Task<OperationResult> Run(RequestAttempt attempt, AttemptPhase step,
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

        var result = await RunLocked(attempt, step, apply, actor, token);
        if (result is OperationResult.Reserved or OperationResult.Aborted or OperationResult.Committed)
            await transaction.CommitAsync(token);
        return result;
    }

    private async Task<OperationResult> RunLocked(RequestAttempt attempt, AttemptPhase step,
        Func<PrescriptionRequest, CancellationToken, Task>? apply, OperationAuthority actor,
        CancellationToken token, Func<bool>? rejected = null)
    {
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
        if (status.CurrentValue == "pending" && (!ownsPending || step is AttemptPhase.Reserve or AttemptPhase.Inspect))
            return OperationResult.Pending;
        if (step == AttemptPhase.Inspect)
            return OperationResult.Unknown;
        if (request.Revision != attempt.Revision || request.State != attempt.State ||
            request.State is "refused" or "completed" or "cancelled")
            return OperationResult.Stale;

        // Fencing may win before admission. Consuming the same generation in
        // both paths stops the old reservation as well as a delayed completion.
        var available = current == attempt.Generation && !same;
        OperationResult result;
        if (step == AttemptPhase.Reserve && available)
        {
            status.CurrentValue = "pending";
            generation.CurrentValue = current + 1;
            result = OperationResult.Reserved;
        }
        else if (step == AttemptPhase.Complete && ownsPending)
        {
            await apply!(request, token);
            // CustomerFlow updates the business state and revision through parameterised SQL.
            if (rejected != null) await entry.ReloadAsync(token);
            status.CurrentValue = rejected?.Invoke() == true ? "aborted" : "committed";
            generation.CurrentValue = attempt.Generation + 2;
            result = status.CurrentValue == "committed" ? OperationResult.Committed : OperationResult.Aborted;
        }
        else if (step == AttemptPhase.Fence && (ownsPending || available))
        {
            status.CurrentValue = "aborted";
            generation.CurrentValue = attempt.Generation + 2;
            result = OperationResult.Aborted;
        }
        else return OperationResult.Stale;

        operation.CurrentValue = id;
        var audit = db.Add(new AuditEvent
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
        audit.State = EntityState.Detached;
        return result;
    }
}
