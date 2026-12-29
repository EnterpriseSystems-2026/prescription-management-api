using PrescriptionManagement.Api.Authentication;
using PrescriptionManagement.Api.Persistence;

namespace PrescriptionManagement.Api.Tests;

public sealed class StockPolicyTests
{
    private static readonly DateTime Midnight = new(2027, 1, 16, 5, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2027, 1, 15);

    private static StockRead Read(DateTime utc, int units, int days = 0, string zone = "America/New_York")
    {
        var item = new Medicine { MedicineId = "M101", DisplayName = "Example", DobCheck = false };
        static StockBatch Row(string id, int count, DateOnly date) => new()
        {
            StoreId = "B",
            MedicineId = "M101",
            BatchId = id,
            LotCode = id,
            OnHand = count,
            ExpiresOn = date
        };
        return StockRead.Build("B", zone, utc, item,
            [Row("X", 5, Today.AddDays(-1)), Row("Y", units, Today.AddDays(days)), Row("Z", 6, Today.AddMonths(1))]);
    }

    [Fact]
    public void InclusiveUntilStoreMidnight()
    {
        var before = Midnight.AddMinutes(-1);
        Assert.Equal(6, Read(before, 4, -1).Value!.Summary.UsableUnits);
        Assert.Equal(10, Read(before, 4).Value!.Summary.UsableUnits);
        Assert.Equal(10, Read(before, 4, 1).Value!.Summary.UsableUnits);
        Assert.Equal(6, Read(Midnight, 4).Value!.Summary.UsableUnits);
        var march = Read(new DateTime(2027, 3, 1, 12, 0, 0, DateTimeKind.Utc), 4).Value!;
        Assert.Equal(15, march.PhysicalUnits);
        Assert.Equal(0, march.Summary.UsableUnits);
        Assert.Equal("expiredOnly", march.Summary.Availability);
        Assert.True(march.Summary.LowStock);
    }

    [Fact]
    public void WarningClearsWhenBalanceRecovers()
    {
        foreach (var count in new[] { 11, 10, 9, 10 })
        {
            var view = Read(Midnight.AddMinutes(-1), count - 6).Value!.Summary;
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
    public void InvalidDataWithholdsBothViews()
    {
        foreach (var read in new[] { Read(Midnight, int.MaxValue), Read(Midnight, -1),
            Read(Midnight, 1, zone: ""), Read(Midnight, 1, zone: "Invalid/Zone") })
        {
            Assert.Null(read.Value);
            Assert.Equal(503, read.Status);
            Assert.Equal("unavailable", read.Error);
        }
    }
}
