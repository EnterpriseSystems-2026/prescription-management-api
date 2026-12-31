using PrescriptionManagement.Api.Stock;
using static PrescriptionManagement.Api.Authentication.SessionEndpoints;

namespace PrescriptionManagement.Api.Authentication;

public sealed class SessionService(SessionManager sessions)
{
    private static readonly CookieOptions Options = new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Lax,
        Path = "/"
    };

    public async Task<IResult> Login(HttpContext http, string username, string password)
    {
        var source = http.Connection.RemoteIpAddress?.ToString() ?? "local";
        var login = await sessions.Login(username, password, source, http.TraceIdentifier, http.Request.Cookies[Cookie]);
        if (login.RetryAfter > 0)
            http.Response.Headers.RetryAfter = login.RetryAfter.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (login.Error is { } code)
            return Failure(http, code switch { "rateLimited" => 429, "unauthenticated" => 401, _ => 503 }, code);
        http.Response.Cookies.Append(Cookie, login.Ticket!, Options);
        return Results.Ok(login.View);
    }

    public async Task<IResult> Read(HttpContext http) =>
        await Check(http, null, null, null) ?? Failure(http, 503, "unavailable");

    internal async Task<IResult?> Check(HttpContext http, int? version, string[]? choice, WorkspacePolicy? policy,
        CounterWork? work = null)
    {
        var decision = await sessions.Check(http.Request.Cookies[Cookie], http.TraceIdentifier, version, choice,
            policy?.Operation, policy == null ? null : () => policy.Resolve(http), policy?.MedicineId, work, policy?.Audit, policy?.Report);
        if (decision.ClearTicket) http.Response.Cookies.Delete(Cookie, Options);
        if (decision.Access is not { } access) return Failure(http, 401, "unauthenticated");
        switch (decision.Result)
        {
            case SelectionResult.Changed:
                http.Response.Cookies.Append(Cookie, decision.Ticket!, Options);
                return Results.Ok(access.View);
            case SelectionResult.Current:
                if (work != null) return access.Response == null
                    ? Failure(http, 503, "unavailable") : CounterResponse(http, access.Response);
                if (policy == null) return Results.Ok(access.View);
                if (access.Scope == null) return Failure(http, 403, "accessDenied");
                if (access.ReportPage != null) http.Features.Set(access.ReportPage);
                if (access.Page != null) http.Features.Set(access.Page);
                if (access.MedicineId != null)
                {
                    if (access.Stock == null) return Failure(http, 503, "unavailable");
                    var stock = StockRead.From(access.Stock);
                    if (stock.Error is { } error) return Failure(http, stock.Status, error);
                    http.Features.Set(stock);
                }
                http.Features.Set(access.Scope);
                return null;
            case SelectionResult.Uncertain: return Failure(http, 503, "outcomeUnknown");
            case SelectionResult.Cleared: return Failure(http, 403, "contextRevoked");
            case SelectionResult.Stale: return Failure(http, 409, "staleContext");
            case SelectionResult.Inactive: return Failure(http, 401, "unauthenticated");
            case SelectionResult.AuditUnavailable: return Failure(http, 503, "auditUnavailable");
            default: return Failure(http, 403, "accessDenied");
        }
    }

    internal async Task<IResult> RecoverClearance(HttpContext http)
    {
        // The failed lookup transaction has been disposed. Revoke independently if storage is reachable.
        try
        {
            await sessions.RecoverClearance(http.Request.Cookies[Cookie], http.TraceIdentifier);
        }
        catch (Exception)
        {
            http.RequestServices.GetRequiredService<ILogger<SessionService>>()
                .LogError("Reconcile failed encounter clearance {Reference}", http.TraceIdentifier);
        }
        http.Response.Cookies.Delete(Cookie, Options);
        return Failure(http, 503, "unavailable");
    }

    public async Task<IResult> Logout(HttpContext http)
    {
        var result = await sessions.Logout(http.Request.Cookies[Cookie], http.TraceIdentifier);
        if (result != LogoutResult.Inactive) http.Response.Cookies.Delete(Cookie, Options);
        return result == LogoutResult.Revoked ? Results.NoContent() : Failure(http, 401, "unauthenticated");
    }
}
