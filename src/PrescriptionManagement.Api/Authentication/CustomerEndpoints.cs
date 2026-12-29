using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrescriptionManagement.Api.Authentication;

internal static partial class SessionEndpoints
{
    private sealed record CustomerRoute(Operation Operation);
    private sealed record CustomerCall(Operation Operation, int Version);

    private sealed record Initial([property: JsonPropertyName("customerId")] string? CustomerId,
        [property: JsonPropertyName("name")] string? Name, [property: JsonPropertyName("birthDate")] string? BirthDate);
    private sealed record Recheck([property: JsonPropertyName("expectedRevision")] int? Revision,
        [property: JsonPropertyName("type")] string? Type, [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("birthDate")] string? BirthDate);

    private static void MapCustomerRoutes(WebApplication app)
    {
        app.MapPost("/api/v1/prescriptions", HandleCustomer)
            .WithMetadata(new CustomerRoute(Operation.OpenPrescription))
            .WithName("openRequest").Accepts<Initial>("application/json").Produces(201);
        app.MapGet("/api/v1/customers/{customerId}", HandleCustomer)
            .WithMetadata(new CustomerRoute(Operation.Customer)).WithName("getCustomer");
        app.MapGet("/api/v1/customers/{customerId}/medication-history", HandleCustomer)
            .WithMetadata(new CustomerRoute(Operation.MedicationHistory)).WithName("getHistory")
            .Produces<MedicationHistory>();
        app.MapPost("/api/v1/prescriptions/{requestId}/verifications", HandleCustomer)
            .WithMetadata(new CustomerRoute(Operation.ManagePrescription))
            .WithName("verifyRequest").Accepts<Recheck>("application/json");
    }

    private static async Task<IResult> HandleCustomer(HttpContext http, CustomerFlow flow, SessionService sessions)
    {
        var call = http.Features.Get<CustomerCall>();
        if (call == null) return Failure(http, 403, "accessDenied");
        if (call.Operation is Operation.Customer or Operation.MedicationHistory)
        {
            var request = http.Request.Headers["X-Request-Id"].ToString();
            var customer = (string?)http.Request.RouteValues["customerId"];
            return await sessions.Check(http, call.Version, null, null,
                new CounterWork(call.Operation, false, (w, id) =>
                    flow.ReadVerified(w, id, request, customer, call.Operation, http.RequestAborted)))
                ?? Failure(http, 503, "unavailable");
        }

        // Never hold a database lock while waiting for a request body.
        var recheck = call.Operation == Operation.ManagePrescription;
        CustomerAnswers answers;
        try
        {
            if (!http.Request.HasJsonContentType() || http.Request.ContentLength > 8192)
                return Failure(http, 400, "invalidRequest");
            var bytes = new byte[8193];
            var length = await http.Request.Body.ReadAtLeastAsync(bytes, bytes.Length, false, http.RequestAborted);
            if (length > 8192) return Failure(http, 400, "invalidRequest");
            if (recheck)
            {
                var input = JsonSerializer.Deserialize<Recheck>(bytes.AsSpan(0, length), Input);
                if (input?.Type != "customerMatch") return Failure(http, 400, "invalidRequest");
                answers = new(null, input.Name, input.BirthDate, input.Revision, (string?)http.Request.RouteValues["requestId"]);
            }
            else
            {
                var input = JsonSerializer.Deserialize<Initial>(bytes.AsSpan(0, length), Input);
                if (input == null) return Failure(http, 400, "invalidRequest");
                answers = new(input.CustomerId, input.Name, input.BirthDate, null, null);
            }
        }
        catch (JsonException) { return Failure(http, 400, "invalidRequest"); }

        IResult? refusal;
        try
        {
            refusal = await sessions.Check(http, call.Version, null, null,
                new CounterWork(call.Operation, true, async (w, _) =>
                {
                    var outcome = await flow.Begin(w);
                    if (outcome.RetryAfter > 0)
                        http.Response.Headers.RetryAfter = outcome.RetryAfter.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    return outcome;
                }));
        }
        catch
        {
            // An uncertain clearance must not leave a usable browser session.
            return await sessions.RecoverClearance(http);
        }
        if (refusal != null) return refusal;
        return await sessions.Check(http, call.Version, null, null,
            new CounterWork(call.Operation, false, (w, id) => flow.Match(w, id, answers)))
            ?? Failure(http, 503, "unavailable");
    }

    internal static IResult? CounterResponse(HttpContext http, CounterOutcome outcome)
    {
        if (!outcome.Success)
        {
            var status = outcome.Reason switch
            {
                "invalidRequest" => 400,
                "accessDenied" or "matchFailed" => 403,
                "notFound" => 404,
                "staleContext" or "staleRevision" or "terminalState" or "notReady" => 409,
                "invalidInput" => 422,
                "rateLimited" => 429,
                _ => 503
            };
            return Failure(http, status, outcome.Reason);
        }
        if (outcome.CreatedRequestId is { } id) return Results.Created("/api/v1/prescriptions/" + id, outcome.Body);
        return outcome.Body == null ? null : Results.Ok(outcome.Body);
    }
}
