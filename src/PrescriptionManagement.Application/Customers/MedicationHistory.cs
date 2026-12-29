namespace PrescriptionManagement.Application.Customers;

public sealed record HistoryEntry(string Source, string Reference, string MedicineName, DateOnly? TakenOn);

public sealed record MedicationHistory(DateTime? ReviewedAt, string Status, HistoryEntry[] Entries)
{
    internal static async Task<MedicationHistory?> Read(ICustomerStore store, Customer person, CancellationToken token)
    {
        var rows = await store.History(person.CustomerId, token);
        var entries = new List<HistoryEntry>(rows.Count);
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.EntryId) || string.IsNullOrWhiteSpace(row.Label)) return null;
            DateOnly? day = null;
            if (row.Source == "completed")
            {
                if (row.EventDate == null || row.StoreZone == null) return null;
                var utc = DateTime.SpecifyKind(row.EventDate.Value, DateTimeKind.Utc);
                day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc,
                    TimeZoneInfo.FindSystemTimeZoneById(row.StoreZone)));
            }
            else if (row.EventDate.HasValue) day = DateOnly.FromDateTime(row.EventDate.Value);
            entries.Add(new(row.Source, row.EntryId, row.Label, day));
        }
        return Build(person.HistoryReviewedAt, entries);
    }

    public static MedicationHistory Build(DateTime? reviewed, IReadOnlyCollection<HistoryEntry> entries) =>
        new(reviewed.HasValue ? DateTime.SpecifyKind(reviewed.Value, DateTimeKind.Utc) : null,
            entries.Count > 0 ? "recorded" : reviewed.HasValue ? "reviewedEmpty" : "unknown",
            entries.OrderByDescending(x => x.TakenOn)
                .ThenBy(x => x.Source, StringComparer.Ordinal)
                .ThenBy(x => x.Reference, StringComparer.Ordinal).ToArray());
}
