using PrescriptionManagement.Domain.Stock;

namespace PrescriptionManagement.Application.Stock;

internal static class StockWarning
{
    public static string? Text(string storeId, string medicineId, int usableUnits) =>
        StockPolicy.IsLow(usableUnits) ? FormattableString.Invariant(
            $"Store {storeId} · {medicineId} · {usableUnits} usable units remaining") : null;
}

public sealed record StockSummary(string StoreId, string MedicineId, string MedicineName,
    DateOnly BusinessDate, bool DobCheck, int UsableUnits, string Availability, bool LowStock, string? WarningText);

public sealed record BatchView(string BatchId, string LotCode, DateOnly ExpiresOn, int OnHand, int UsableUnits);

public sealed record InventoryView(StockSummary Summary, int PhysicalUnits, BatchView[] Batches);

public abstract record StockResult
{
    public string? Error => this switch
    {
        Success => null,
        MissingStore => "accessDenied",
        UnknownMedicine => "unknownMedicine",
        _ => "unavailable"
    };

    public sealed record Success(InventoryView Inventory) : StockResult;
    public sealed record MissingStore : StockResult;
    public sealed record UnknownMedicine : StockResult;
    public sealed record Unavailable : StockResult;
}
