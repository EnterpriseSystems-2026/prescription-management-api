using PrescriptionManagement.Api.Stock;
using PrescriptionManagement.Application.Stock;
using PrescriptionManagement.Domain.Stock;

namespace PrescriptionManagement.Api.Tests;

public sealed class StockPolicyTests
{
    private static readonly DateTime Midnight = new(2027, 1, 16, 5, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2027, 1, 15);

    [Fact]
    public void AllocationIsAllOrNothingAndBreaksExpiryTiesByBatchId()
    {
        StockBatch Lot(string id, int days) => new()
        {
            BatchId = id, StoreId = "A", MedicineId = "M101", LotCode = id,
            ExpiresOn = Today.AddDays(days), OnHand = 2
        };
        var lots = new[] { Lot("Z", 0), Lot("A", 1), Lot("B", 0), Lot("X", -1) };
        var plan = StockPolicy.Allocate("line", 3, Today, lots)!;
        Assert.Equal(new[] { ("B", 2), ("Z", 1) }, plan.Select(x => (x.BatchId, x.Units)));
        Assert.Null(StockPolicy.Allocate("line", 7, Today, lots));
        Assert.Throws<ArgumentOutOfRangeException>(() => StockPolicy.Allocate("line", 0, Today, lots));
        Assert.All(lots, x => Assert.Equal(2, x.OnHand));
    }

    private sealed class Reader(StoreStock? stock) : IStockReader
    {
        public Task<StoreStock?> ReadAsync(string storeId, string medicineId)
        {
            Assert.Equal("B", storeId);
            Assert.Equal("M101", medicineId);
            return Task.FromResult(stock);
        }
    }

    private static async Task<StockRead> Query(StoreStock? stock, DateTime utc)
    {
        var useCase = new GetStockAvailability(new Reader(stock));
        return StockRead.From(await useCase.ExecuteAsync("B", "M101", utc));
    }

    private static Task<StockRead> Read(DateTime utc, int units, int days = 0, string zone = "America/New_York")
    {
        StockLot[] lots = [
            new("X", "X", Today.AddDays(-1), 5),
            new("Y", "Y", Today.AddDays(days), units),
            new("Z", "Z", Today.AddMonths(1), 6)
        ];
        return Query(new StoreStock(zone, new StockMedicine("M101", "Example", false), lots), utc);
    }

    [Fact]
    public async Task MissingStoreAndMedicineDifferFromEmptyInventory()
    {
        Assert.Equal(new StockRead(null, 403, "accessDenied"), await Query(null, Midnight));
        Assert.Equal(new StockRead(null, 404, "unknownMedicine"), await Query(new("UTC", null, []), Midnight));
        var empty = await Query(new("UTC", new("M101", "Example", true), []), Midnight);
        Assert.Equal(200, empty.Status);
        Assert.Empty(empty.Value!.Batches);
        Assert.Equal("outOfStock", empty.Value.Summary.Availability);
        Assert.True(empty.Value.Summary.DobCheck);
    }

    [Fact]
    public async Task InclusiveUntilStoreMidnight()
    {
        var before = Midnight.AddMinutes(-1);
        Assert.Equal(6, (await Read(before, 4, -1)).Value!.Summary.UsableUnits);
        Assert.Equal(10, (await Read(before, 4)).Value!.Summary.UsableUnits);
        Assert.Equal(10, (await Read(before, 4, 1)).Value!.Summary.UsableUnits);
        Assert.Equal(6, (await Read(Midnight, 4)).Value!.Summary.UsableUnits);
        var march = (await Read(new DateTime(2027, 3, 1, 12, 0, 0, DateTimeKind.Utc), 4)).Value!;
        Assert.Equal(15, march.PhysicalUnits);
        Assert.Equal(0, march.Summary.UsableUnits);
        Assert.Equal("expiredOnly", march.Summary.Availability);
        Assert.True(march.Summary.LowStock);
    }

    [Fact]
    public async Task WarningClearsWhenBalanceRecovers()
    {
        foreach (var count in new[] { 11, 10, 9, 10 })
        {
            var view = (await Read(Midnight.AddMinutes(-1), count - 6)).Value!.Summary;
            Assert.Equal(count, view.UsableUnits);
            Assert.Equal(count < 10, view.LowStock);
            if (view.LowStock)
            {
                Assert.Contains("Store B", view.WarningText);
                Assert.Contains("M101", view.WarningText);
                Assert.Contains("9 usable", view.WarningText);
            }
            else Assert.Null(view.WarningText);
        }
    }

    [Fact]
    public async Task InvalidDataWithholdsBothViews()
    {
        foreach (var read in await Task.WhenAll(new[] { Read(Midnight, int.MaxValue), Read(Midnight, -1),
            Read(Midnight, 1, zone: ""), Read(Midnight, 1, zone: "Invalid/Zone") }))
        {
            Assert.Null(read.Value);
            Assert.Equal(503, read.Status);
            Assert.Equal("unavailable", read.Error);
        }
    }
}
