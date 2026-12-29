using Microsoft.EntityFrameworkCore;
using PrescriptionManagement.Api.Persistence;
using PrescriptionManagement.Application.Stock;
using PrescriptionManagement.Domain.Stock;

namespace PrescriptionManagement.Api.Stock;

internal sealed class EfStockReader(PrescriptionContext db) : IStockReader
{
    public async Task<StoreStock?> ReadAsync(string storeId, string medicineId)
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
        if (rows.Count == 0) return null;
        var first = rows[0];
        if (first.Medicine is not { } item) return new(first.TimeZone, null, []);
        var batches = rows.Select(x => x.Batch).OfType<StockBatch>()
            .Select(x => new StockLot(x.BatchId, x.LotCode, x.ExpiresOn, x.OnHand)).ToArray();
        return new(first.TimeZone, new StockMedicine(item.MedicineId, item.DisplayName, item.DobCheck), batches);
    }
}
