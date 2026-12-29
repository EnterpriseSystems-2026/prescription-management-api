using Microsoft.EntityFrameworkCore;

namespace PrescriptionManagement.Api.Persistence;

public sealed class StockBatch
{
    public required string BatchId { get; set; }
    public required string StoreId { get; set; }
    public required string MedicineId { get; set; }
    public required string LotCode { get; set; }
    public required DateOnly ExpiresOn { get; set; }
    public required int OnHand { get; set; }
}

public sealed partial class PrescriptionContext
{
    private static void MapStockBatches(ModelBuilder model)
    {
        var batch = model.Entity<StockBatch>();
        batch.ToTable("stock_batches", table =>
        {
            table.HasCheckConstraint("ck_stock_on_hand", "on_hand >= 0");
            table.HasCheckConstraint("ck_stock_lot", "REGEXP_LIKE(lot_code, '[^[:space:]]')");
        });
        batch.HasKey(x => x.BatchId);
        batch.Property(x => x.ExpiresOn).HasColumnType("date")
            .HasConversion(d => d.ToDateTime(TimeOnly.MinValue), d => DateOnly.FromDateTime(d));
        batch.HasOne<Store>().WithMany().HasForeignKey(x => x.StoreId);
        batch.HasOne<Medicine>().WithMany().HasForeignKey(x => x.MedicineId);
        batch.HasIndex(x => new { x.StoreId, x.MedicineId, x.LotCode }).IsUnique();
        batch.HasIndex(x => new { x.StoreId, x.MedicineId, x.ExpiresOn, x.BatchId });
    }
}
