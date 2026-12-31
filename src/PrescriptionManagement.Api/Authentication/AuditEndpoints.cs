using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace PrescriptionManagement.Api.Authentication;

internal static partial class SessionEndpoints
{
    private sealed class AuditRoute;
    private const string CursorHeader = "X-Audit-Cursor";

    private static IDataProtector Protector(HttpContext http) =>
        http.RequestServices.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Drugs4U.AuditPage.v1", Convert.ToHexString(SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(http.Request.Cookies[Cookie] ?? ""))),
                http.Request.Headers["X-Context-Version"].ToString());

    private static void MapAudit(WebApplication app)
    {
        app.MapGet("/api/v1/audit-events", (HttpContext http) =>
        {
            if (http.Features.Get<AuditPage>() is not { } page) return Failure(http, 503, "unavailable");
            if ((long)page.Page * page.PageSize < page.TotalRows && page.Events.Length > 0)
            {
                var last = page.Events[^1];
                var next = http.Features.Get<AuditQuery>()! with
                {
                    Page = page.Page + 1, After = new(last.AtUtc, last.EventId, page.TotalRows)
                };
                http.Response.Headers[CursorHeader] = Protector(http).Protect(JsonSerializer.Serialize(next));
            }
            return Results.Ok(page);
        }).WithMetadata(new AuditRoute(), new WorkspacePolicy(Operation.Audit,
            _ => Task.FromResult(new AccessTarget([])))).WithName("listAuditEvents").Produces<AuditPage>();
    }

    private static AuditQuery? ParseAudit(HttpContext http)
    {
        var q = http.Request.Query;
        if (q.Any(p => p.Key is not ("start" or "end" or "action" or "page" or "pageSize") ||
            p.Value.Count != 1)) return null;
        static bool Utc(string? value, out DateTime time) => DateTime.TryParseExact(value,
            ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFF'Z'",
             "yyyy-MM-dd'T'HH:mm:ss'+00:00'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFF'+00:00'"],
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out time);
        int Number(string name, int fallback) => !q.ContainsKey(name) ? fallback :
            int.TryParse(q[name], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        if (!Utc(q["start"], out var start) || !Utc(q["end"], out var end)) return null;
        var query = new AuditQuery(start, end, q["action"].FirstOrDefault(), Number("page", 1), Number("pageSize", 25));
        if (http.Request.Headers.TryGetValue(CursorHeader, out var cursor))
        {
            if (cursor.Count != 1 || cursor.ToString().Length > 2048) return null;
            try
            {
                var next = JsonSerializer.Deserialize<AuditQuery>(Protector(http).Unprotect(cursor.ToString()));
                if (next == null || next with { After = null } != query) return null;
                query = next;
            }
            catch (CryptographicException) { return null; }
        }
        if (!query.Valid) return null;
        http.Features.Set(query);
        return query;
    }
}
