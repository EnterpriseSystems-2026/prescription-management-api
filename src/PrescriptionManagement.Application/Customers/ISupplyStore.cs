namespace PrescriptionManagement.Application.Customers;

public sealed record SupplyReceipt(string RequestId, string ReceiptRef, DateTime CompletedAt,
    string StoreId, string MedicineId, string MedicineName, int Units, int UsableAfter, string CustomerId, int Revision);

public enum SupplyStatus { Completed, Recovered, Denied, Stale, Pending, Shortage, Inconsistent, NotReady, RuleChanged }

public sealed record SupplyResult(SupplyStatus Status, SupplyReceipt? Receipt = null);

// The caller owns the authorised Counter transaction and must commit before returning a receipt.
public interface ISupplyStore
{
    Task<SupplyResult> Supply(Workspace workspace, string assignment, string requestId,
        int revision, CancellationToken token, bool recoveryOnly = false);
}
