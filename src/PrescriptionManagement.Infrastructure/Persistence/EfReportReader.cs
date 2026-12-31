using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace PrescriptionManagement.Infrastructure.Persistence;

internal sealed class EfReportReader(PrescriptionContext db) : IReportReader
{
    public Task<Store[]> Stores(string[] ids, CancellationToken token)
    {
        var stores = db.Set<Store>().AsNoTracking();
        if (ids.Length != 0) stores = stores.Where(s => ids.Contains(s.StoreId));
        return stores.OrderBy(s => s.StoreId).Take(101).ToArrayAsync(token);
    }

    private sealed record Result(long RowCount, decimal UnitCount, string? ReceiptRef, DateTime? CompletedAt,
        string? StoreId, string? CustomerId, string? MedicineId, int? Units);

    public async Task<ReportPage> Read(ReportQuery query, StoreWindow[] windows, CancellationToken token)
    {
        static string? SqlTime(DateTime? time) => time?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var scope = JsonSerializer.Serialize(windows.Select(w => new
        {
            w.StoreId, Start = SqlTime(w.Start), End = SqlTime(w.End)
        }));
        var customer = query.Filters.CustomerId ?? "";
        var medicine = query.Filters.MedicineId ?? "";
        long offset = (long)(query.Page - 1) * query.PageSize;

        // Completion PK and unique request_items.request_id give one row per receipt.
        // A single statement keeps totals and page consistent even when the page is empty.
        var data = await db.Database.SqlQuery<Result>($"""
            WITH matches_scoped AS (
                SELECT c.receipt_ref, c.completed_at, a.store_id, r.customer_id, i.medicine_id, i.units
                FROM JSON_TABLE({scope}, '$[*]' COLUMNS (
                    store_id VARCHAR(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin PATH '$.StoreId',
                    start_utc DATETIME PATH '$.Start', end_utc DATETIME PATH '$.End'
                )) AS permitted
                JOIN staff_assignments a ON a.store_id = permitted.store_id
                JOIN prescription_requests r ON r.opened_by = a.assignment_id AND r.state = 'completed'
                JOIN completions c ON c.request_id = r.request_id AND c.confirmed_by = r.opened_by
                JOIN request_items i ON i.request_id = r.request_id
                WHERE (permitted.start_utc IS NULL OR c.completed_at >= permitted.start_utc)
                  AND (permitted.end_utc IS NULL OR c.completed_at < permitted.end_utc)
                  AND ({customer} = '' OR r.customer_id = {customer})
                  AND ({medicine} = '' OR i.medicine_id = {medicine})
            )
            SELECT totals.RowCount, totals.UnitCount, p.receipt_ref AS ReceiptRef, p.completed_at AS CompletedAt,
                   p.store_id AS StoreId, p.customer_id AS CustomerId, p.medicine_id AS MedicineId, p.units AS Units
            FROM (SELECT COUNT(*) AS RowCount, COALESCE(SUM(units), 0) AS UnitCount FROM matches_scoped) totals
            LEFT JOIN (SELECT * FROM matches_scoped ORDER BY completed_at DESC, receipt_ref DESC
                       LIMIT {query.PageSize} OFFSET {offset}) p ON TRUE
            ORDER BY p.completed_at DESC, p.receipt_ref DESC
            """).ToListAsync(token);
        var count = checked((int)data[0].RowCount);
        var rows = data.Where(r => r.ReceiptRef != null).Select(r => new ReportRow(r.ReceiptRef!,
            DateTime.SpecifyKind(r.CompletedAt!.Value, DateTimeKind.Utc), r.StoreId!, r.CustomerId!,
            r.MedicineId!, r.Units!.Value)).ToArray();
        return new(query.Filters, count, checked((int)data[0].UnitCount), count, query.Page, query.PageSize, rows);
    }
}
