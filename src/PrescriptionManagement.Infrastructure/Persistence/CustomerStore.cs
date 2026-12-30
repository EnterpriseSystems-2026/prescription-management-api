using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace PrescriptionManagement.Infrastructure.Persistence;

internal sealed class CustomerStore(PrescriptionContext db) : ICustomerStore
{
    public ValueTask<SessionEncounter?> Encounter(string sessionId) =>
        db.Set<SessionEncounter>().FindAsync(sessionId);

    public void Add(SessionEncounter slot) => db.Add(slot);
    public void Add(PrescriptionRequest request) => db.Add(request);
    public void Add(Verification evidence) => db.Add(evidence);

    public Task<string> StoreZone(string storeId) =>
        db.Set<Store>().Where(x => x.StoreId == storeId).Select(x => x.TimeZone).SingleAsync();

    public async Task<Customer?> CustomerAtLock(string id) =>
        (await db.Set<Customer>().FromSql($"SELECT * FROM customers WHERE customer_id = {id} FOR SHARE")
            .AsNoTracking().ToListAsync()).SingleOrDefault();

    public async Task<PrescriptionRequest?> RequestAtLock(string id) =>
        (await db.Set<PrescriptionRequest>().FromSql($"SELECT * FROM prescription_requests WHERE request_id = {id} FOR SHARE")
            .AsNoTracking().ToListAsync()).SingleOrDefault();

    public async Task<RequestLockResult> RequestForUpdate(string id, bool noWait, CancellationToken token)
    {
        try
        {
            var query = noWait
                ? db.Set<PrescriptionRequest>().FromSql($"SELECT * FROM prescription_requests WHERE request_id = {id} FOR UPDATE NOWAIT")
                : db.Set<PrescriptionRequest>().FromSql($"SELECT * FROM prescription_requests WHERE request_id = {id} FOR UPDATE");
            var request = (await query.AsNoTracking().ToListAsync(token)).SingleOrDefault();
            if (request == null) return new(null, false, false);
            var slot = await db.Set<PrescriptionRequest>().AsNoTracking().Where(x => x.RequestId == id)
                .Select(x => new { Generation = EF.Property<long>(x, "OperationGeneration"),
                    Id = EF.Property<string?>(x, "OperationId"), Status = EF.Property<string?>(x, "OperationStatus") })
                .SingleOrDefaultAsync(token);
            if (slot == null) return new(null, false, false);
            return new(request, false, slot.Status == "pending" && db.ExecutingOperation != slot.Id, slot.Generation);
        }
        catch (MySqlException ex) when (ex.Number is 3572 or 1205)
        {
            return new(null, true, false);
        }
    }

    public Task<RequestItem?> Line(string requestId, CancellationToken token) =>
        db.Set<RequestItem>().AsNoTracking().SingleOrDefaultAsync(x => x.RequestId == requestId, token);

    public async Task<Medicine?> MedicineAtLock(string medicineId, CancellationToken token) =>
        (await db.Set<Medicine>().FromSql($"SELECT * FROM medicines WHERE medicine_id = {medicineId} FOR SHARE")
            .AsNoTracking().ToListAsync(token)).SingleOrDefault();

    public Task<string?> ProductOutcome(string requestId, int revision, CancellationToken token) =>
        db.Set<Verification>().AsNoTracking()
            .Where(x => x.RequestId == requestId && x.Revision == revision && x.CheckType == "productDob")
            .OrderByDescending(x => x.CheckedAt).ThenByDescending(x => x.EventId)
            .Select(x => x.Outcome)
            .FirstOrDefaultAsync(token);

    public Task InsertLine(string itemId, string requestId, string medicineId, int units, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO request_items(item_id, request_id, medicine_id, units)
            VALUES ({itemId}, {requestId}, {medicineId}, {units})
            """, token);

    public Task UpdateLine(string requestId, string medicineId, int units, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE request_items SET medicine_id = {medicineId}, units = {units}
            WHERE request_id = {requestId}
            """, token);

    public Task<int> UpdateRequest(string requestId, int expectedRevision, int newRevision, string newState,
        DateTime updatedAt, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE prescription_requests
            SET revision = {newRevision}, state = {newState}, updated_at = {updatedAt}
            WHERE request_id = {requestId} AND revision = {expectedRevision}
            """, token);

    public Task<bool> HasMatch(string? eventId, string requestId, int revision, string assignment) =>
        db.Set<Verification>().AnyAsync(x => x.EventId == eventId &&
                x.RequestId == requestId && x.Revision == revision && x.CheckedBy == assignment &&
                x.CheckType == "customerMatch" && x.Outcome == "pass");

    public async Task<(string[] Allergies, string[] Conditions)> Profile(string customerId)
    {
        var allergies = await db.Set<Allergy>().Where(x => x.CustomerId == customerId)
            .OrderBy(x => x.AllergyId).Select(x => x.Substance).ToArrayAsync();
        var conditions = await db.Set<CustomerCondition>().Where(x => x.CustomerId == customerId)
            .OrderBy(x => x.ConditionId).Select(x => x.Description).ToArrayAsync();
        return (allergies, conditions);
    }

    public Task<List<HistoryRow>> History(string customerId, CancellationToken token)
    {
        // One statement gives both branches the same snapshot under READ COMMITTED.
        // Left joins keep broken completed records visible so we can withhold an incomplete result.
        return db.Database.SqlQuery<HistoryRow>($"""
            SELECT 'prior' AS Source, prior_id AS EntryId, medicine_name AS Label,
                   CAST(taken_on AS DATETIME(6)) AS EventDate, NULL AS StoreZone
            FROM prior_medications WHERE customer_id = {customerId}
            UNION ALL
            SELECT 'completed', i.item_id, i.medicine_name_snapshot, c.completed_at, s.time_zone
            FROM prescription_requests r
            JOIN staff_assignments a ON a.assignment_id = r.opened_by
            JOIN stores s ON s.store_id = a.store_id
            LEFT JOIN completions c ON c.request_id = r.request_id
            LEFT JOIN request_items i ON i.request_id = r.request_id
            WHERE r.customer_id = {customerId} AND r.state = 'completed'
            """).ToListAsync(token);
    }
}
