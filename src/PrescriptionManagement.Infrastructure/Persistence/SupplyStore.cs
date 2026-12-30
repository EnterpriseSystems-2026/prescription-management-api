using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PrescriptionManagement.Domain.Stock;

namespace PrescriptionManagement.Infrastructure.Persistence;

public sealed class SupplyStore(PrescriptionContext db, TimeProvider clock) : ISupplyStore
{
    // Use the same scoped transaction as GrantSelectionStore. Staff, session and
    // current grants are locked first. Never open an independent stock transaction.
    public async Task<SupplyResult> Supply(Workspace workspace, string assignment, string requestId,
        int revision, CancellationToken token, bool recoveryOnly = false)
    {
        if (db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted ||
            db.ChangeTracker.Entries().Any(e => e.Entity is RequestItem or StockBatch ||
                e.Entity is PrescriptionRequest r && (r.RequestId != requestId ||
                    (!recoveryOnly && db.ExecutingOperation == null))))
            throw new InvalidOperationException("Supply requires a fresh READ COMMITTED transaction.");
        if (workspace.Role != "counter" || workspace.Stores.Length != 1)
            return new(SupplyStatus.Denied);
        var store = workspace.Stores.Single();
        var customers = new CustomerStore(db);
        var request = (await db.Set<PrescriptionRequest>().FromSql($"""
            SELECT * FROM prescription_requests WHERE request_id = {requestId} FOR UPDATE
            """).ToListAsync(token)).SingleOrDefault();
        if (request == null || request.OpenedBy != assignment)
            return new(SupplyStatus.Denied);
        if (db.Entry(request).Property<string?>("OperationStatus").CurrentValue == "pending" &&
            (db.ExecutingOperation == null || db.Entry(request).Property<string?>("OperationId").CurrentValue != db.ExecutingOperation))
            return new(SupplyStatus.Pending);
        if (request.Revision != revision) return new(SupplyStatus.Stale);
        if (request.State != "completed" && (recoveryOnly || request.State != "ready"))
            return new(SupplyStatus.NotReady);

        var item = (await db.Set<RequestItem>().FromSql($"""
            SELECT * FROM request_items WHERE request_id = {requestId} FOR UPDATE
            """).ToListAsync(token)).SingleOrDefault();
        if (item == null || item.Units <= 0) return new(SupplyStatus.Denied);
        var completion = await db.Set<Completion>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.RequestId == requestId, token);
        if (request.State == "completed")
        {
            if (completion == null || completion.ConfirmedBy != assignment || item.UsableAfter == null ||
                item.MedicineNameSnapshot == null || !await Active(workspace, assignment, store, token))
                return new(SupplyStatus.Denied);
            var allocated = await (from movement in db.Set<StockMovement>()
                                   join batch in db.Set<StockBatch>() on movement.BatchId equals batch.BatchId
                                   where movement.ItemId == item.ItemId
                                   select new { batch.StoreId, batch.MedicineId, movement.Units }).ToListAsync(token);
            if (allocated.Any(x => x.StoreId != store || x.MedicineId != item.MedicineId) ||
                allocated.Sum(x => (long)x.Units) != item.Units)
                return new(SupplyStatus.Inconsistent);
            return new(SupplyStatus.Recovered, Receipt(request, completion, item, store));
        }
        if (completion != null || item.UsableAfter != null || item.MedicineNameSnapshot != null ||
            await db.Set<StockMovement>().AnyAsync(x => x.ItemId == item.ItemId, token))
            return new(SupplyStatus.Inconsistent);

        var slot = await customers.Encounter(workspace.SessionId);
        var person = await customers.CustomerAtLock(request.CustomerId);
        if (person is not { Registration: "active" } || slot == null || slot.RequestId != requestId ||
            slot.ContextVersion != workspace.Version || slot.AssignmentId != assignment ||
            slot.RequestRevision != revision || slot.IdentityVersion != person.IdentityVersion ||
            !await customers.HasMatch(slot.VerificationId, requestId, revision, assignment))
            return new(SupplyStatus.Denied);
        var medicine = await customers.MedicineAtLock(item.MedicineId, token);
        if (medicine == null) return new(SupplyStatus.Denied);
        var decisions = await db.Set<Verification>().AsNoTracking()
            .Where(x => x.RequestId == requestId && x.Revision == revision && x.CheckType == "productDob")
            .Select(x => new { x.CheckedBy, x.Outcome }).Take(2).ToListAsync(token);
        if (!medicine.DobCheck && decisions.Count != 0) return new(SupplyStatus.RuleChanged);
        if (medicine.DobCheck && (decisions.Count != 1 || decisions[0].CheckedBy != assignment ||
            decisions[0].Outcome != "pass"))
            return new(SupplyStatus.Denied);

        var lots = await db.Set<StockBatch>().FromSql($"""
            SELECT * FROM stock_batches WHERE store_id = {store} AND medicine_id = {item.MedicineId}
            ORDER BY expires_on, batch_id FOR UPDATE
            """).ToListAsync(token);
        if (!await Active(workspace, assignment, store, token)) return new(SupplyStatus.Denied);
        var zone = await customers.StoreZone(store);
        var now = clock.GetUtcNow().UtcDateTime;
        // Return exactly the precision stored in MySQL DATETIME(6) on the first response too.
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        var balance = StockPolicy.Calculate(zone, now,
            lots.Select(x => new StockLot(x.BatchId, x.LotCode, x.ExpiresOn, x.OnHand)));
        if (balance == null) return new(SupplyStatus.Inconsistent);
        var plan = StockPolicy.Allocate(item.ItemId, item.Units, balance.BusinessDate, lots);
        if (plan == null) return new(SupplyStatus.Shortage);
        var byId = lots.ToDictionary(x => x.BatchId, StringComparer.Ordinal);
        foreach (var movement in plan)
        {
            byId[movement.BatchId].OnHand -= movement.Units;
            db.Add(movement);
        }
        item.MedicineNameSnapshot = medicine.DisplayName;
        item.UsableAfter = balance.UsableUnits - item.Units;
        request.State = "completed";
        request.UpdatedAt = now;
        slot.Clear();
        completion = new Completion
        {
            RequestId = requestId, ReceiptRef = Guid.NewGuid().ToString("N"),
            ConfirmedBy = assignment, CompletedAt = now
        };
        db.Add(completion);
        var supplyEvent = db.Add(new AuditEvent
        {
            EventId = Guid.NewGuid().ToString("N"), AtUtc = now, ActorStaffId = workspace.StaffId,
            EffectiveRole = workspace.Role, Action = "supply", Outcome = "success", Reason = "completed",
            TargetRef = requestId, CorrelationId = completion.ReceiptRef,
            ScopeSnapshot = System.Text.Json.JsonSerializer.Serialize(new { store, assignment, revision })
        });
        await db.SaveChangesAsync(token);
        supplyEvent.State = EntityState.Detached;
        return new(SupplyStatus.Completed, Receipt(request, completion, item, store));
    }

    private Task<bool> Active(Workspace workspace, string assignment, string store, CancellationToken token)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return (from session in db.Set<StaffSession>()
                join link in db.Set<SessionAssignment>() on session.SessionId equals link.SessionId
                join grant in db.Set<StaffAssignment>() on link.AssignmentId equals grant.AssignmentId
                where session.SessionId == workspace.SessionId && session.StaffId == workspace.StaffId &&
                      session.RevokedAt == null && session.ExpiresAt > now && session.ContextVersion == workspace.Version &&
                      session.SelectedRole == "counter" && grant.Role == "counter" && grant.StoreId == store &&
                      grant.AssignmentId == assignment && grant.ActiveFrom <= now &&
                      (grant.ActiveUntil == null || now < grant.ActiveUntil)
                select grant.AssignmentId).AnyAsync(token);
    }

    private static SupplyReceipt Receipt(PrescriptionRequest request, Completion completion, RequestItem item, string store) =>
        new(completion.RequestId, completion.ReceiptRef, completion.CompletedAt, store, item.MedicineId,
            item.MedicineNameSnapshot!, item.Units, item.UsableAfter!.Value, request.CustomerId, request.Revision);
}
