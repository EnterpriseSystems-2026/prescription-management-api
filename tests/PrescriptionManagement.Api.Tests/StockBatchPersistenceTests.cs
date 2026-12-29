using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using PrescriptionManagement.Api.Persistence;
using static PrescriptionManagement.Api.Tests.SessionPersistenceTests;

namespace PrescriptionManagement.Api.Tests;

public sealed class StockBatchPersistenceTests
{
    [Fact]
    public void BatchHasTwoRestrictedOwnersAndNoStoredAggregate()
    {
        using var db = new DesignTimeFactory().CreateDbContext([]);
        var entity = db.Model.FindEntityType(typeof(StockBatch))!;
        Assert.Equal("stock_batches", entity.GetTableName());
        Assert.Equal(6, entity.GetProperties().Count());
        Assert.All(entity.GetProperties(), p => Assert.False(p.IsNullable));
        Assert.Equal("date", entity.FindProperty(nameof(StockBatch.ExpiresOn))!.GetColumnType());
        var owners = entity.GetForeignKeys().ToArray();
        Assert.Equal(2, owners.Length);
        Assert.All(owners, fk => Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior));
        Assert.Contains(owners, fk => fk.PrincipalEntityType.ClrType == typeof(Store));
        Assert.Contains(owners, fk => fk.PrincipalEntityType.ClrType == typeof(Medicine));
    }

    private static StockBatch Batch(string id, int units, DateOnly expiry, string store = "A",
        string medicine = "M101", string? lot = null) => new()
        {
            BatchId = id,
            StoreId = store,
            MedicineId = medicine,
            LotCode = lot ?? "LOT-" + id,
            ExpiresOn = expiry,
            OnHand = units
        };

    [DisposableMySqlFact]
    public void StockBatchRoundTrip()
    {
        using var writer = Open("m");
        using var reader = Open("r");
        var day = new DateOnly(2027, 1, 15);
        Assert.Empty(writer.Set<StockBatch>());
        Assert.False(reader.Set<Medicine>().Any(x => x.MedicineId == "M999"));
        foreach (var id in new[] { "M103", "M104", "M105" })
            writer.Add(new Medicine { MedicineId = id, DisplayName = "Sample item " + id, DobCheck = false });
        writer.AddRange(
            Batch("A0", 5, day.AddDays(-1)),
            Batch("A1", 4, new(2027, 1, 31)),
            Batch("A2", 6, new(2027, 2, 28)),
            Batch("B1", 24, new(2027, 3, 31), store: "B"),
            Batch("A3", 12, new(2027, 5, 31), medicine: "M102"),
            Batch("B2", 14, new(2027, 5, 31), "B", "M102"),
            Batch("A4", 3, day.AddDays(-1), medicine: "M104"),
            Batch("A5", 0, new(2027, 1, 31), medicine: "M105"));
        writer.SaveChanges();
        writer.ChangeTracker.Clear();

        StockBatch[] Rows(string store, string medicine) => reader.Set<StockBatch>().AsNoTracking()
            .Where(b => b.StoreId == store && b.MedicineId == medicine)
            .OrderBy(b => b.ExpiresOn).ThenBy(b => b.BatchId).ToArray();

        var a = Rows("A", "M101");
        Assert.Equal(new[] { "A0", "A1", "A2" }, a.Select(b => b.BatchId));
        Assert.Equal(15, a.Sum(b => b.OnHand));
        Assert.Equal(10, a.Where(b => b.ExpiresOn >= day).Sum(b => b.OnHand));
        var other = Assert.Single(Rows("B", "M101"));
        Assert.Equal(("B1", 24, new DateOnly(2027, 3, 31)), (other.BatchId, other.OnHand, other.ExpiresOn));
        Assert.Equal(12, Assert.Single(Rows("A", "M102")).OnHand);
        Assert.Equal(14, Assert.Single(Rows("B", "M102")).OnHand);
        var expired = Assert.Single(Rows("A", "M104"));
        Assert.True(expired.ExpiresOn < day && expired.OnHand == 3);
        Assert.Equal(0, Assert.Single(Rows("A", "M105")).OnHand);
        Assert.True(reader.Set<Medicine>().Any(x => x.MedicineId == "M103"));
        Assert.Empty(Rows("A", "M103"));
        Assert.Empty(Rows("a", "M101"));
        Assert.Empty(Rows("A", "m101"));

        void Reject(StockBatch row, int number)
        {
            writer.Add(row);
            var error = Assert.Throws<DbUpdateException>(() => writer.SaveChanges());
            Assert.Equal(number, Assert.IsType<MySqlException>(error.InnerException).Number);
            writer.ChangeTracker.Clear();
        }
        Reject(Batch("A1", 1, day, lot: "OTHER"), 1062);
        Reject(Batch("COPY", 1, day, lot: "LOT-A1"), 1062);
        Reject(Batch("NEG", -1, day), 3819);
        Reject(Batch("BLANK", 1, day, lot: " \t "), 3819);
        Reject(Batch("NO_STORE", 1, day, store: "Z"), 1452);
        Reject(Batch("NO_MED", 1, day, medicine: "M999"), 1452);

        // Prove the uniqueness boundary and calendar mapping without changing the opening fixture.
        using (var tx = writer.Database.BeginTransaction())
        {
            writer.AddRange(Batch("T1", 1, day, store: "B", lot: "LOT-A1"),
                Batch("T2", 1, day, medicine: "M102", lot: "LOT-A1"),
                Batch("T3", 1, day, medicine: "M102", lot: "lot-a1"));
            writer.SaveChanges();
            writer.ChangeTracker.Clear();
            var tie = writer.Set<StockBatch>().Where(x => x.MedicineId == "M102" && x.ExpiresOn == day)
                .OrderBy(x => x.ExpiresOn).ThenBy(x => x.BatchId).ToArray();
            Assert.Equal(new[] { "T2", "T3" }, tie.Select(x => x.BatchId));
            Assert.All(tie, b => Assert.Equal(day, b.ExpiresOn));
            tx.Rollback();
        }
        Assert.Equal(8, reader.Set<StockBatch>().Count());
    }
}
