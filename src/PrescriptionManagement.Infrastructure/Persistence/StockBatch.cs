using Microsoft.EntityFrameworkCore;

namespace PrescriptionManagement.Infrastructure.Persistence;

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

        var movement = model.Entity<StockMovement>();
        movement.ToTable("stock_movements", t => t.HasCheckConstraint("ck_movement_units", "units > 0"));
        movement.HasKey(x => new { x.ItemId, x.BatchId });
        movement.HasOne<RequestItem>().WithMany().HasForeignKey(x => x.ItemId);
        movement.HasOne<StockBatch>().WithMany().HasForeignKey(x => x.BatchId);
        movement.HasIndex(x => x.BatchId);
    }
}
