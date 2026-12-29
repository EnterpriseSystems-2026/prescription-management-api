namespace PrescriptionManagement.Domain.Stock;

public sealed record StockLot(string BatchId, string LotCode, DateOnly ExpiresOn, int OnHand)
{
    public int UsableOn(DateOnly date) => ExpiresOn >= date ? OnHand : 0;
}

public sealed record StockAvailability(DateOnly BusinessDate, int PhysicalUnits, int UsableUnits)
{
    public bool LowStock => UsableUnits < 10;
    public string State => UsableUnits > 0 ? "available" : PhysicalUnits > 0 ? "expiredOnly" : "outOfStock";
}

public static class StockPolicy
{
    public static StockAvailability? Calculate(string zone, DateTime utc, IEnumerable<StockLot> lots)
    {
        if (string.IsNullOrWhiteSpace(zone) || !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var timeZone))
            return null;

        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, timeZone));
        int physical = 0, usable = 0;
        foreach (var lot in lots)
        {
            if (lot.OnHand < 0 || lot.OnHand > int.MaxValue - physical) return null;
            physical += lot.OnHand;
            usable += lot.UsableOn(date);
        }
        return new(date, physical, usable);
    }
}
