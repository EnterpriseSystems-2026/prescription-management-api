using System.Text.Json;
using PrescriptionManagement.Domain.Stock;

namespace PrescriptionManagement.Application.Customers;

public sealed record ReceiptLine(string MedicineId, int Units, int UsableBefore, int UsableAfter,
    bool LowStock, string? WarningText);

public sealed record Receipt(string ReceiptRef, string RequestId, int Revision, string CustomerId,
    string StoreId, DateTime CompletedAt, ReceiptLine[] Lines);

public sealed partial class CustomerFlow
{
    public async Task<CounterOutcome> Confirm(Workspace workspace, string assignment, string requestId,
        int revision, CancellationToken token, bool recoveryOnly = false, bool envelope = false)
    {
        if (!Identifier.IsValid(requestId)) return Reject("invalidRequest");
        if (revision < 1) return Reject("invalidInput");
        var result = await supply.Supply(workspace, assignment, requestId, revision, token, recoveryOnly);
        if (result.Receipt is not { } saved)
            return Reject(result.Status switch
            {
                SupplyStatus.Denied => "accessDenied",
                SupplyStatus.Stale => "staleRevision",
                SupplyStatus.Pending => "savePending",
                SupplyStatus.Shortage => "insufficientStock",
                SupplyStatus.NotReady => "notReady",
                SupplyStatus.RuleChanged => "ruleChanged",
                _ => "unavailable"
            });

        var low = StockPolicy.IsLow(saved.UsableAfter);
        var line = new ReceiptLine(saved.MedicineId, saved.Units, checked(saved.UsableAfter + saved.Units),
            saved.UsableAfter, low, low ? FormattableString.Invariant(
                $"Store {saved.StoreId} · {saved.MedicineId} · {saved.UsableAfter} usable units remaining") : null);
        var receipt = new Receipt(saved.ReceiptRef, requestId, saved.Revision, saved.CustomerId, saved.StoreId,
            saved.CompletedAt, [line]);
        object body = envelope ? new
        {
            requestId, saved.CustomerId, saved.StoreId, saved.Revision, state = "completed",
            line = new { saved.MedicineId, saved.Units }, next = "receipt", receipt
        } : receipt;
        return new(body, true, result.Status == SupplyStatus.Completed ? "supplyConfirmed" : "receiptRecovered",
            AuditScope: JsonSerializer.Serialize(new { saved.StoreId, requestId, revision }));
    }
}
