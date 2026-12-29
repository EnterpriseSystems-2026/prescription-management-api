using PrescriptionManagement.Domain.Stock;

namespace PrescriptionManagement.Application.Stock;

public sealed class GetStockAvailability(IStockReader reader)
{
    public async Task<StockResult> ExecuteAsync(string storeId, string medicineId, DateTime utc)
    {
        var stock = await reader.ReadAsync(storeId, medicineId);
        if (stock == null) return new StockResult.MissingStore();
        if (stock.Medicine is not { } item) return new StockResult.UnknownMedicine();

        var totals = StockPolicy.Calculate(stock.TimeZone, utc, stock.Lots);
        if (totals == null) return new StockResult.Unavailable();

        var warning = totals.LowStock
            ? $"Store {storeId}, medicine {item.MedicineId}: {totals.UsableUnits} usable units remaining."
            : null;
        var summary = new StockSummary(storeId, item.MedicineId, item.DisplayName, totals.BusinessDate,
            item.DobCheck, totals.UsableUnits, totals.State, totals.LowStock, warning);
        var batches = stock.Lots.Select(lot => new BatchView(lot.BatchId, lot.LotCode, lot.ExpiresOn,
            lot.OnHand, lot.UsableOn(totals.BusinessDate))).ToArray();
        return new StockResult.Success(new InventoryView(summary, totals.PhysicalUnits, batches));
    }
}
