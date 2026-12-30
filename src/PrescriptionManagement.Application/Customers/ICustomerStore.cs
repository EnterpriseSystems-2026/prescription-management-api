namespace PrescriptionManagement.Application.Customers;

public sealed record RequestLockResult(PrescriptionRequest? Request, bool LockedBusy, bool OperationPending,
    long Generation = 0);

public interface ICustomerStore
{
    ValueTask<SessionEncounter?> Encounter(string sessionId);
    void Add(SessionEncounter slot);
    void Add(PrescriptionRequest request);
    void Add(Verification evidence);
    Task<string> StoreZone(string storeId);
    Task<Customer?> CustomerAtLock(string id);
    Task<PrescriptionRequest?> RequestAtLock(string id);
    Task<RequestLockResult> RequestForUpdate(string id, bool noWait, CancellationToken token);
    Task<RequestItem?> Line(string requestId, CancellationToken token);
    Task<Medicine?> MedicineAtLock(string medicineId, CancellationToken token);
    Task<string?> ProductOutcome(string requestId, int revision, CancellationToken token);
    Task InsertLine(string itemId, string requestId, string medicineId, int units, CancellationToken token);
    Task UpdateLine(string requestId, string medicineId, int units, CancellationToken token);
    Task<int> UpdateRequest(string requestId, int expectedRevision, int newRevision, string newState, DateTime updatedAt, CancellationToken token);
    Task<bool> HasMatch(string? eventId, string requestId, int revision, string assignment);
    Task<(string[] Allergies, string[] Conditions)> Profile(string customerId);
    Task<List<HistoryRow>> History(string customerId, CancellationToken token);
}

public sealed class HistoryRow
{
    public required string Source { get; init; }
    public string? EntryId { get; init; }
    public string? Label { get; init; }
    public DateTime? EventDate { get; init; }
    public string? StoreZone { get; init; }
}
