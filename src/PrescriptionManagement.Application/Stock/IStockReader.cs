using PrescriptionManagement.Domain.Stock;

namespace PrescriptionManagement.Application.Stock;

public sealed record StockMedicine(string MedicineId, string DisplayName, bool DobCheck);

public sealed record StoreStock(string TimeZone, StockMedicine? Medicine, IReadOnlyList<StockLot> Lots);

public interface IStockReader
{
    // Null means missing store. A missing medicine differs from a known medicine with no lots.
    Task<StoreStock?> ReadAsync(string storeId, string medicineId);
}
