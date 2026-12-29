using Microsoft.EntityFrameworkCore;
using PrescriptionManagement.Api.Persistence;

namespace PrescriptionManagement.Api.Authentication;

internal static partial class SessionEndpoints
{
    private sealed class StockRoute;

    private static void MapStockRoutes(WebApplication app)
    {
        const string root = "/api/v1/stores/{storeId}/";
        static WorkspacePolicy Policy(Operation operation) => new(operation, http =>
            Task.FromResult(new AccessTarget([(string)http.Request.RouteValues["storeId"]!])));

        app.MapGet(root + "availability", (HttpContext http) =>
            http.Features.Get<StockRead>()?.Value is { } value
                ? Results.Ok(value.Summary) : Failure(http, 503, "unavailable"))
            .WithMetadata(new StockRoute(), Policy(Operation.Availability))
            .WithName("getAvailability").Produces<StockSummary>();
        app.MapGet(root + "inventory", (HttpContext http) =>
            http.Features.Get<StockRead>()?.Value is { } value
                ? Results.Ok(value) : Failure(http, 503, "unavailable"))
            .WithMetadata(new StockRoute(), Policy(Operation.Inventory))
            .WithName("getInventory").Produces<InventoryView>();
    }
}

internal sealed record StockSummary(string StoreId, string MedicineId, string MedicineName,
    DateOnly BusinessDate, bool DobCheck, int UsableUnits, string Availability, bool LowStock, string? WarningText);

internal sealed record BatchView(string BatchId, string LotCode, DateOnly ExpiresOn, int OnHand, int UsableUnits);

internal sealed record InventoryView(StockSummary Summary, int PhysicalUnits, BatchView[] Batches);

internal sealed record StockRead(InventoryView? Value, int Status, string? Error)
{
    internal static async Task<StockRead> Load(PrescriptionContext db, string storeId, string medicineId, DateTime utc)
    {
        // Left joins distinguish an unknown store, an unknown medicine and a known medicine with no lots.
        var rows = await (
            from store in db.Set<Store>()
            where store.StoreId == storeId
            join product in db.Set<Medicine>() on medicineId equals product.MedicineId into products
            from medicine in products.DefaultIfEmpty()
            join lot in db.Set<StockBatch>() on new { store.StoreId, medicine.MedicineId }
                equals new { lot.StoreId, lot.MedicineId } into lots
            from batch in lots.DefaultIfEmpty()
            orderby batch.ExpiresOn, batch.BatchId
            select new { store.TimeZone, Medicine = medicine, Batch = batch }
        ).AsNoTracking().ToListAsync();
        if (rows.Count == 0) return new(null, 403, "accessDenied");
        if (rows[0].Medicine is not { } item) return new(null, 404, "unknownMedicine");
        return Build(storeId, rows[0].TimeZone, utc, item, rows.Select(x => x.Batch).OfType<StockBatch>());
    }

    internal static StockRead Build(string store, string zone, DateTime utc, Medicine item, IEnumerable<StockBatch> rows)
    {
        if (string.IsNullOrWhiteSpace(zone) || !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var timeZone))
            return new(null, 503, "unavailable");
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, timeZone));
        var batches = new List<BatchView>();
        long physical = 0, usable = 0;
        foreach (var row in rows)
        {
            physical += row.OnHand;
            if (row.OnHand < 0 || physical > int.MaxValue) return new(null, 503, "unavailable");
            var eligible = row.ExpiresOn >= date ? row.OnHand : 0;
            usable += eligible;
            batches.Add(new(row.BatchId, row.LotCode, row.ExpiresOn, row.OnHand, eligible));
        }
        var state = usable > 0 ? "available" : physical > 0 ? "expiredOnly" : "outOfStock";
        var warning = usable < 10 ? $"Store {store}, medicine {item.MedicineId}: {usable} usable units remaining." : null;
        var summary = new StockSummary(store, item.MedicineId, item.DisplayName, date, item.DobCheck,
            (int)usable, state, warning != null, warning);
        return new(new(summary, (int)physical, batches.ToArray()), 200, null);
    }
}
