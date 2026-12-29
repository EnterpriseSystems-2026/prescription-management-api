namespace PrescriptionManagement.Application.Customers;

public interface ICustomerStore
{
    ValueTask<SessionEncounter?> Encounter(string sessionId);
    void Add(SessionEncounter slot);
    void Add(PrescriptionRequest request);
    void Add(Verification evidence);
    Task<string> StoreZone(string storeId);
    Task<Customer?> CustomerAtLock(string id);
    Task<PrescriptionRequest?> RequestAtLock(string id);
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
