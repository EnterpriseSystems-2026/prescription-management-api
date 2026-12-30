namespace PrescriptionManagement.Domain.Stock;

public sealed record StockLot(string BatchId, string LotCode, DateOnly ExpiresOn, int OnHand)
{
    public int UsableOn(DateOnly date) => ExpiresOn >= date ? OnHand : 0;
}

public sealed record StockAvailability(DateOnly BusinessDate, int PhysicalUnits, int UsableUnits)
{
    public bool LowStock => StockPolicy.IsLow(UsableUnits);
    public string State => UsableUnits > 0 ? "available" : PhysicalUnits > 0 ? "expiredOnly" : "outOfStock";
}

public static class StockPolicy
{
    public static bool IsLow(int usableUnits) => usableUnits < 10;

    // All batches belong to the same locked store and medicine. Plan the whole
    // line before touching a balance. Expiry day itself is eligible.
    public static IReadOnlyList<StockMovement>? Allocate(string itemId, int units, DateOnly date,
        IEnumerable<StockBatch> batches)
    {
        if (units <= 0) throw new ArgumentOutOfRangeException(nameof(units));
        var plan = new List<StockMovement>();
        foreach (var batch in batches.Where(x => x.ExpiresOn >= date && x.OnHand > 0)
                     .OrderBy(x => x.ExpiresOn).ThenBy(x => x.BatchId, StringComparer.Ordinal))
        {
            var take = Math.Min(units, batch.OnHand);
            plan.Add(new StockMovement { ItemId = itemId, BatchId = batch.BatchId, Units = take });
            units -= take;
            if (units == 0) return plan;
        }
        return null;
    }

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
