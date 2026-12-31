using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using PrescriptionManagement.Infrastructure.Persistence;
using PrescriptionManagement.Api.Stock;
using PrescriptionManagement.Application.Stock;

namespace PrescriptionManagement.Api.Authentication;

internal sealed class BrowserBinding : IAntiforgeryAdditionalDataProvider
{
    public string GetAdditionalData(HttpContext context) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(context.Request.Cookies[SessionEndpoints.Cookie] ?? "")));

    public bool ValidateAdditionalData(HttpContext context, string additionalData) =>
        GetAdditionalData(context) == additionalData;
}

internal static partial class SessionEndpoints
{
    internal const string Cookie = "__Host-pms";
    private static readonly JsonSerializerOptions Input = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    public static void AddStaffSessions(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        services.AddSingleton(TimeProvider.System);
        var limits = builder.Configuration.GetSection("Sessions").Get<SessionLimits>() ?? new();
        if (limits.IdleMinutes < 1 || limits.AbsoluteMinutes < limits.IdleMinutes ||
            limits.Failures < 1 || limits.AttemptsPerMinute < 1)
            throw new InvalidOperationException("Invalid session limits.");
        services.AddSingleton(limits);
        services.AddSingleton<Admission>();
        services.AddSingleton(sp => new CustomerWindow(sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<IConfiguration>().GetValue("CustomerVerification:AttemptsPerMinute", 5)));
        services.AddScoped<CustomerFlow>();
        services.AddSingleton<ISessionSecurity, SessionSecurity>();
        services.AddScoped<SessionManager>();
        services.AddScoped<SessionService>();
        services.AddScoped<GetStockAvailability>();
        services.AddSingleton<IAntiforgeryAdditionalDataProvider, BrowserBinding>();
        services.AddAntiforgery(o =>
        {
            o.HeaderName = "X-CSRF-Token";
            o.SuppressReadingTokenFromFormBody = true;
            o.Cookie.Name = "__Host-pms-csrf";
            o.Cookie.Path = "/";
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
        });
        services.AddPrescriptionStorage(sp => sp.GetRequiredService<IConfiguration>().GetConnectionString("Pms"),
            sp => sp.GetRequiredService<IConfiguration>()["Audit:ReaderPassword"]);
        services.AddScoped<ReviewAudit>();
        services.AddScoped<PrescriptionReport>();
    }

    public static void MapStaffSessions(this WebApplication app)
    {
        MapCustomerRoutes(app);
        app.MapStockRoutes();
        MapAudit(app);
        MapReport(app);
        var group = app.MapGroup("/api/v1/session").WithTags("Staff sessions").WithMetadata(new SessionRoute());
        group.MapGet("/csrf", (HttpContext http, IAntiforgery csrf) =>
            Results.Ok(new { token = csrf.GetAndStoreTokens(http).RequestToken })).WithName("getCsrf");
        group.MapPost("", Login).WithName("login").Accepts<Credentials>("application/json");
        group.MapGet("", (HttpContext http, SessionService service) => service.Read(http)).WithName("getSession");
        group.MapPost("/logout", (HttpContext http, SessionService service) => service.Logout(http)).WithName("logout").Produces(204);
        group.MapPut("/workspace", ChooseWorkspace).WithName("chooseWorkspace").Accepts<Choice>("application/json");
    }

    private sealed class SessionRoute { }
    private sealed record Choice([property: JsonPropertyName("grantIds")] string[]? GrantIds);

    private static bool Version(HttpContext http, out int version) =>
        int.TryParse(http.Request.Headers["X-Context-Version"].ToString(),
            System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out version)
        && version > 0;

    private static async Task<IResult> ChooseWorkspace(HttpContext http, SessionService service)
    {
        if (!Version(http, out var version) || !http.Request.HasJsonContentType() || http.Request.ContentLength > 8192)
            return Failure(http, 400, "invalidRequest");
        Choice? choice;
        try
        {
            var buffer = new byte[8193];
            var count = await http.Request.Body.ReadAtLeastAsync(buffer, buffer.Length, false, http.RequestAborted);
            if (count > 8192) return Failure(http, 400, "invalidRequest");
            choice = JsonSerializer.Deserialize<Choice>(buffer.AsSpan(0, count), Input);
        }
        catch (JsonException) { return Failure(http, 400, "invalidRequest"); }
        if (choice?.GrantIds is not { Length: >= 1 and <= 100 } ids ||
            ids.Any(id => !Identifier.IsValid(id)) || ids.Distinct().Count() != ids.Length)
            return Failure(http, 422, "invalidInput");
        return await service.Check(http, version, ids, null) ?? Failure(http, 503, "unavailable");
    }

    public static async Task Guard(HttpContext http, RequestDelegate next)
    {
        if (!http.Request.Path.StartsWithSegments("/api/v1"))
        {
            await next(http);
            return;
        }
        http.TraceIdentifier = Guid.NewGuid().ToString("N");
        http.Response.Headers.CacheControl = "no-store";
        try
        {
            var request = http.Request;
            if (!request.IsHttps)
            {
                await Failure(http, 400, "invalidRequest").ExecuteAsync(http);
                return;
            }
            if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
            {
                var origin = http.RequestServices.GetRequiredService<IConfiguration>()["Sessions:Origin"];
                if (!Uri.TryCreate(origin, UriKind.Absolute, out var expected) || expected.Scheme != "https" ||
                    origin != expected.GetLeftPart(UriPartial.Authority) || request.Headers.Origin.ToString() != origin ||
                    request.Headers["X-CSRF-Token"].ToString().Length is < 1 or > 512 ||
                    !await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http))
                {
                    await Failure(http, 403, "accessDenied").ExecuteAsync(http);
                    return;
                }
            }
            var metadata = http.GetEndpoint()?.Metadata;
            if (metadata?.GetMetadata<SessionRoute>() == null)
            {
                if (metadata?.GetMetadata<CustomerRoute>() is { } route)
                {
                    if (!Version(http, out var context))
                    {
                        await Failure(http, 400, "invalidRequest").ExecuteAsync(http);
                        return;
                    }
                    http.Features.Set(new CustomerCall(route.Operation, context));
                    await next(http);
                    return;
                }
                var policy = metadata?.GetMetadata<WorkspacePolicy>();
                if (policy == null || !Version(http, out var version))
                {
                    var failure = policy == null ? Failure(http, 403, "accessDenied") : Failure(http, 400, "invalidRequest");
                    await failure.ExecuteAsync(http);
                    return;
                }
                if (metadata?.GetMetadata<StockRoute>() != null)
                {
                    var query = request.Query;
                    if (!Identifier.IsValid(request.RouteValues["storeId"] as string) ||
                        query.Count != 1 || !query.TryGetValue("medicineId", out var medicine) ||
                        medicine.Count != 1 || !Identifier.IsValid(medicine[0]))
                    {
                        await Failure(http, 400, "invalidRequest").ExecuteAsync(http);
                        return;
                    }
                    policy = policy with { MedicineId = medicine[0] };
                }
                if (metadata?.GetMetadata<AuditRoute>() != null)
                {
                    var query = ParseAudit(http);
                    if (query == null)
                    {
                        await Failure(http, 400, "invalidRequest").ExecuteAsync(http);
                        return;
                    }
                    policy = policy with { Audit = () => http.RequestServices.GetRequiredService<ReviewAudit>()
                        .Execute(query, http.RequestAborted) };
                }
                if (metadata?.GetMetadata<ReportRoute>() != null)
                {
                    var query = ParseReport(request.Query);
                    if (query == null || query.Filters.From > query.Filters.To)
                    {
                        var error = query == null ? Failure(http, 400, "invalidRequest") : Failure(http, 422, "invalidInput");
                        await error.ExecuteAsync(http);
                        return;
                    }
                    policy = policy with { Report = workspace => http.RequestServices
                        .GetRequiredService<PrescriptionReport>().Execute(workspace, query, http.RequestAborted) };
                }
                var denied = await http.RequestServices.GetRequiredService<SessionService>().Check(http, version, null, policy);
                if (denied != null)
                {
                    await denied.ExecuteAsync(http);
                    return;
                }
            }
            await next(http);
        }
        catch (Exception) when (!http.Response.HasStarted && !http.RequestAborted.IsCancellationRequested)
        {
            http.RequestServices.GetRequiredService<ILogger<SessionService>>()
                .LogError("Session operation unavailable. Reference {Reference}", http.TraceIdentifier);
            http.Response.Headers.Remove("Set-Cookie");
            await Failure(http, 503, "unavailable").ExecuteAsync(http);
        }
    }

    private static async Task<IResult> Login(HttpContext http, SessionService service)
    {
        if (!http.Request.HasJsonContentType() || http.Request.ContentLength > 8192)
            return Failure(http, 400, "invalidRequest");
        Credentials? body;
        try
        {
            var buffer = new byte[8193];
            var size = await http.Request.Body.ReadAtLeastAsync(buffer, buffer.Length, false, http.RequestAborted);
            if (size > 8192) return Failure(http, 400, "invalidRequest");
            body = JsonSerializer.Deserialize<Credentials>(buffer.AsSpan(0, size), Input);
        }
        catch (JsonException) { return Failure(http, 400, "invalidRequest"); }
        if (body == null || string.IsNullOrWhiteSpace(body.Username) || body.Username.Length > 128 ||
            body.Password is not { Length: >= 1 and <= 256 })
            return Failure(http, 422, "invalidInput");
        return await service.Login(http, body.Username, body.Password);
    }

    private sealed class Credentials
    {
        [JsonPropertyName("username")] public string? Username { get; set; }
        [JsonPropertyName("password")] public string? Password { get; set; }
    }

    internal static IResult Failure(HttpContext http, int status, string code)
    {
        if (status == StatusCodes.Status401Unauthorized)
            http.Response.Headers.WWWAuthenticate = "Session realm=\"staff\"";

        return Results.Json(new
        {
            type = "urn:drugs4u:problem:" + code,
            title = Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(status),
            status,
            code,
            correlationId = http.TraceIdentifier
        }, statusCode: status, contentType: "application/problem+json");
    }
}
