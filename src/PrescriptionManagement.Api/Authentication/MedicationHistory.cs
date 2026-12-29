using Microsoft.EntityFrameworkCore;
using PrescriptionManagement.Api.Persistence;

namespace PrescriptionManagement.Api.Authentication;

internal sealed record HistoryEntry(string Source, string Reference, string MedicineName, DateOnly? TakenOn);

internal sealed record MedicationHistory(DateTime? ReviewedAt, string Status, HistoryEntry[] Entries)
{
    private sealed class HistoryRow
    {
        public required string Source { get; init; }
        public string? EntryId { get; init; }
        public string? Label { get; init; }
        public DateTime? EventDate { get; init; }
        public string? StoreZone { get; init; }
    }

    internal static async Task<MedicationHistory?> Read(PrescriptionContext db, Customer person, CancellationToken token)
    {
        // One statement gives both branches the same snapshot under READ COMMITTED.
        // Left joins keep broken completed records visible so we can withhold an incomplete result.
        var rows = await db.Database.SqlQuery<HistoryRow>($"""
            SELECT 'prior' AS Source, prior_id AS EntryId, medicine_name AS Label,
                   CAST(taken_on AS DATETIME(6)) AS EventDate, NULL AS StoreZone
            FROM prior_medications WHERE customer_id = {person.CustomerId}
            UNION ALL
            SELECT 'completed', i.item_id, i.medicine_name_snapshot, c.completed_at, s.time_zone
            FROM prescription_requests r
            JOIN staff_assignments a ON a.assignment_id = r.opened_by
            JOIN stores s ON s.store_id = a.store_id
            LEFT JOIN completions c ON c.request_id = r.request_id
            LEFT JOIN request_items i ON i.request_id = r.request_id
            WHERE r.customer_id = {person.CustomerId} AND r.state = 'completed'
            """).ToListAsync(token);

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

    internal static MedicationHistory Build(DateTime? reviewed, IReadOnlyCollection<HistoryEntry> entries) =>
        new(reviewed.HasValue ? DateTime.SpecifyKind(reviewed.Value, DateTimeKind.Utc) : null,
            entries.Count > 0 ? "recorded" : reviewed.HasValue ? "reviewedEmpty" : "unknown",
            entries.OrderByDescending(x => x.TakenOn)
                .ThenBy(x => x.Source, StringComparer.Ordinal)
                .ThenBy(x => x.Reference, StringComparer.Ordinal).ToArray());
}
