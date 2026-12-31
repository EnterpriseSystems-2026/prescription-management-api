namespace PrescriptionManagement.Application.Sessions;

public sealed record ReportFilters(string[] StoreIds, DateOnly? From, DateOnly? To, string? CustomerId, string? MedicineId);
public sealed record ReportQuery(ReportFilters Filters, int Page, int PageSize);
public sealed record ReportRow(string ReceiptRef, DateTime CompletedAt, string StoreId, string CustomerId,
    string MedicineId, int Units);
public sealed record ReportPage(ReportFilters Filters, int TotalPrescriptions, int TotalUnits, int TotalRows,
    int Page, int PageSize, ReportRow[] Rows);

public sealed record StoreWindow(string StoreId, DateTime? Start, DateTime? End);

public interface IReportReader
{
    Task<Store[]> Stores(string[] ids, CancellationToken token);
    Task<ReportPage> Read(ReportQuery query, StoreWindow[] windows, CancellationToken token);
}

public sealed class PrescriptionReport(IReportReader reader)
{
    public async Task<ReportPage?> Execute(Workspace workspace, ReportQuery query, CancellationToken token)
    {
        if (!workspace.Allows(Operation.PrescriptionReport)) return null;
        var filters = query.Filters;
        var ids = filters.StoreIds;
        // Only the organisation role may expand an omitted selection to the whole catalogue.
        var catalogue = ids.Length == 0 && workspace.Role == "administrator"
            ? await reader.Stores([], token) : null;
        if (catalogue != null) ids = catalogue.Select(s => s.StoreId).ToArray();
        var scope = workspace.Scope(Operation.PrescriptionReport, new AccessTarget(ids));
        if (scope == null || scope.Length > 100) return null;
        var stores = catalogue ?? await reader.Stores(scope, token);
        if (stores.Length != scope.Length) return null;
        var windows = stores.Select(s =>
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(s.TimeZone);
            return new StoreWindow(s.StoreId, Midnight(filters.From, zone),
                filters.To == DateOnly.MaxValue ? null : Midnight(filters.To?.AddDays(1), zone));
        }).ToArray();
        return await reader.Read(query with { Filters = filters with { StoreIds = scope } }, windows, token);
    }

    // Convert each midnight separately. A store day can be shorter or longer than 24 hours.
    private static DateTime? Midnight(DateOnly? date, TimeZoneInfo zone)
    {
        if (date == null) return null;
        var local = date.Value.ToDateTime(TimeOnly.MinValue);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        return zone.IsAmbiguousTime(local)
            ? new DateTimeOffset(local, zone.GetAmbiguousTimeOffsets(local).Max()).UtcDateTime
            : TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }
}
