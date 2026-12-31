using System.Globalization;

namespace PrescriptionManagement.Api.Authentication;

internal static partial class SessionEndpoints
{
    private sealed class ReportRoute;

    private static void MapReport(WebApplication app)
    {
        app.MapGet("/api/v1/reports/prescriptions", (HttpContext http) =>
            http.Features.Get<ReportPage>() is { } page ? Results.Ok(page) : Failure(http, 503, "unavailable"))
            .WithMetadata(new ReportRoute(), new WorkspacePolicy(Operation.PrescriptionReport,
                _ => Task.FromResult(new AccessTarget([]))))
            .WithName("listPrescriptions").Produces<ReportPage>();
    }

    private static ReportQuery? ParseReport(IQueryCollection q)
    {
        if (q.Any(p => p.Key != "storeId" && (p.Value.Count != 1 ||
            p.Key is not ("from" or "to" or "customerId" or "medicineId" or "page" or "pageSize"))))
            return null;
        var stores = q["storeId"].Select(s => s!).ToArray();
        var customer = q["customerId"].FirstOrDefault();
        var medicine = q["medicineId"].FirstOrDefault();
        if (stores.Length > 100 || stores.Any(s => !Identifier.IsValid(s)) ||
            stores.Distinct().Count() != stores.Length || customer != null && !Identifier.IsValid(customer) ||
            medicine != null && !Identifier.IsValid(medicine)) return null;

        bool Date(string key, out DateOnly? value)
        {
            value = null;
            if (!q.ContainsKey(key)) return true;
            if (!DateOnly.TryParseExact(q[key], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsed) || parsed.Year < 1000) return false;
            value = parsed;
            return true;
        }
        int Number(string key, int fallback) => !q.ContainsKey(key) ? fallback :
            int.TryParse(q[key], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        var page = Number("page", 1);
        var size = Number("pageSize", 25);
        return page < 1 || size is < 1 or > 100 || !Date("from", out var from) || !Date("to", out var to)
            ? null : new(new(stores, from, to, customer, medicine), page, size);
    }
}
