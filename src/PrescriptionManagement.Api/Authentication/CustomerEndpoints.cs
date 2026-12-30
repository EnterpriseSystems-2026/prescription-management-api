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
    private sealed record ProductDecisionRequest([property: JsonPropertyName("expectedRevision")] int? Revision,
        [property: JsonPropertyName("type")] string? Type, [property: JsonPropertyName("outcome")] string? Outcome);
    private sealed record EditRequest([property: JsonPropertyName("expectedRevision")] int? Revision,
        [property: JsonPropertyName("medicineId")] string? MedicineId, [property: JsonPropertyName("units")] int? Units);
    private sealed record ReconcileRequest([property: JsonPropertyName("expectedRevision")] int ExpectedRevision,
        [property: JsonPropertyName("action")] string Action);
    private sealed record RevisionRequest([property: JsonPropertyName("expectedRevision")] int? Revision);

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
        app.MapGet("/api/v1/prescriptions/{requestId}", HandleRequestStatus)
            .WithMetadata(new CustomerRoute(Operation.ManagePrescription)).WithName("getRequest");
        app.MapPatch("/api/v1/prescriptions/{requestId}", HandleEditLine)
            .WithMetadata(new CustomerRoute(Operation.ManagePrescription))
            .WithName("editRequest").Accepts<EditRequest>("application/json");
        app.MapPost("/api/v1/prescriptions/{requestId}/verifications", HandleCustomer)
            .WithMetadata(new CustomerRoute(Operation.ManagePrescription))
            .WithName("verifyRequest").Accepts<Recheck>("application/json");
        app.MapPost("/api/v1/prescriptions/{requestId}/reconcile", HandleReconcile)
            .WithMetadata(new CustomerRoute(Operation.ManagePrescription))
            .WithName("reconcileRequest").Accepts<ReconcileRequest>("application/json");
        app.MapPost("/api/v1/prescriptions/{requestId}/confirm", HandleConfirm)
            .WithMetadata(new CustomerRoute(Operation.ManagePrescription))
            .WithName("confirmRequest").Accepts<RevisionRequest>("application/json").Produces<Receipt>();
        app.MapPost("/api/v1/prescriptions/{requestId}/cancel", HandleCancelRequest)
            .WithMetadata(new CustomerRoute(Operation.ManagePrescription))
            .WithName("cancelRequest").Accepts<RevisionRequest>("application/json");
    }

    private static async Task<(byte[]? Buffer, int Length)> ReadJsonBody(HttpContext http)
    {
        if (!http.Request.HasJsonContentType() || http.Request.ContentLength > 8192) return (null, 0);
        var bytes = new byte[8193];
        var length = await http.Request.Body.ReadAtLeastAsync(bytes, bytes.Length, false, http.RequestAborted);
        return length > 8192 ? (null, 0) : (bytes, length);
    }

    // The client captures both headers before dispatch. Never infer a missing
    // version from the current row: a delayed write would inherit a fresh fence.
    private static CounterAttempt? Attempt(HttpContext http, int? revision, AttemptPhase phase)
    {
        var request = http.Request;
        var id = request.RouteValues["requestId"] as string;
        var version = request.Headers["X-Operation-Version"].ToString().Split('-');
        if (!Identifier.IsValid(id) || revision is null or < 1 ||
            !Guid.TryParseExact(request.Headers["X-Operation-Id"].ToString(), "N", out var operation) ||
            operation == Guid.Empty || version.Length != 2 ||
            !long.TryParse(version[0], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var generation) ||
            generation % 2 != 0 || generation > long.MaxValue - 2 ||
            version[1] is not ("draft" or "pendingId" or "ready" or "refused" or "cancelled"))
            return null;
        return new(id!, operation, generation, version[1], revision.Value, phase);
    }

    private static Task<CounterOutcome> Admit(Workspace _, string __) =>
        Task.FromResult(new CounterOutcome(null, true, "operationReserved"));

    private static async Task<IResult> WriteRequest(HttpContext http, SessionService sessions,
        CustomerCall call, int? revision, Func<Workspace, string, Task<CounterOutcome>> write,
        Func<Workspace, string, Task<CounterOutcome>>? recoverCompleted = null)
    {
        var attempt = Attempt(http, revision, AttemptPhase.Reserve);
        if (attempt == null) return Failure(http, 400, "invalidRequest");
        var refusal = await sessions.Check(http, call.Version, null, null,
            new CounterWork(call.Operation, false, Admit, attempt, recoverCompleted));
        if (refusal != null) return refusal;
        return await sessions.Check(http, call.Version, null, null,
            new CounterWork(call.Operation, false, write, attempt with { Phase = AttemptPhase.Complete }))
            ?? Failure(http, 503, "outcomeUnknown");
    }

    private static async Task<IResult> HandleReconcile(HttpContext http, SessionService sessions)
    {
        var call = http.Features.Get<CustomerCall>();
        if (call == null) return Failure(http, 403, "accessDenied");
        ReconcileRequest? input;
        try
        {
            var (bytes, length) = await ReadJsonBody(http);
            if (bytes == null) return Failure(http, 400, "invalidRequest");
            input = JsonSerializer.Deserialize<ReconcileRequest>(bytes.AsSpan(0, length), Input);
        }
        catch (JsonException) { return Failure(http, 400, "invalidRequest"); }
        if (input == null || input.Action is not ("inspect" or "fence")) return Failure(http, 400, "invalidRequest");
        var attempt = Attempt(http, input.ExpectedRevision,
            input.Action == "inspect" ? AttemptPhase.Inspect : AttemptPhase.Fence);
        if (attempt == null) return Failure(http, 400, "invalidRequest");
        return await sessions.Check(http, call.Version, null, null,
            new CounterWork(call.Operation, false, Admit, attempt)) ?? Failure(http, 503, "outcomeUnknown");
    }

    private static async Task<IResult> HandleRequestStatus(HttpContext http, CustomerFlow flow, SessionService sessions)
    {
        var call = http.Features.Get<CustomerCall>();
        if (call == null) return Failure(http, 403, "accessDenied");
        var requestId = (string?)http.Request.RouteValues["requestId"];
        return await sessions.Check(http, call.Version, null, null,
            new CounterWork(call.Operation, false, (w, id) =>
                flow.GetStatus(w, id, requestId, http.RequestAborted)))
            ?? Failure(http, 503, "unavailable");
    }

    private static async Task<IResult> HandleEditLine(HttpContext http, CustomerFlow flow, SessionService sessions)
    {
        var call = http.Features.Get<CustomerCall>();
        if (call == null) return Failure(http, 403, "accessDenied");
        EditRequest? input;
        try
        {
            var (bytes, length) = await ReadJsonBody(http);
            if (bytes == null) return Failure(http, 400, "invalidRequest");
            input = JsonSerializer.Deserialize<EditRequest>(bytes.AsSpan(0, length), Input);
            if (input == null) return Failure(http, 400, "invalidRequest");
        }
        catch (JsonException) { return Failure(http, 400, "invalidRequest"); }

        var edit = new LineEdit((string?)http.Request.RouteValues["requestId"], input.Revision, input.MedicineId, input.Units);
        return await WriteRequest(http, sessions, call, edit.ExpectedRevision,
            (w, id) => flow.EditLine(w, id, edit, http.RequestAborted));
    }

    private static Task<IResult> HandleConfirm(HttpContext http, CustomerFlow flow, SessionService sessions) =>
        HandleRevision(http, flow, sessions, confirm: true);

    private static Task<IResult> HandleCancelRequest(HttpContext http, CustomerFlow flow, SessionService sessions) =>
        HandleRevision(http, flow, sessions, confirm: false);

    private static async Task<IResult> HandleRevision(HttpContext http, CustomerFlow flow, SessionService sessions, bool confirm)
    {
        var call = http.Features.Get<CustomerCall>();
        if (call == null) return Failure(http, 403, "accessDenied");
        RevisionRequest? input;
        try
        {
            var (bytes, length) = await ReadJsonBody(http);
            if (bytes == null) return Failure(http, 400, "invalidRequest");
            input = JsonSerializer.Deserialize<RevisionRequest>(bytes.AsSpan(0, length), Input);
            if (input == null) return Failure(http, 400, "invalidRequest");
        }
        catch (JsonException) { return Failure(http, 400, "invalidRequest"); }

        var requestId = (string)http.Request.RouteValues["requestId"]!;
        if (confirm)
        {
            if (input.Revision is not > 0) return Failure(http, 422, "invalidInput");
            return await WriteRequest(http, sessions, call, input.Revision,
                (w, id) => flow.Confirm(w, id, requestId, input.Revision.Value, http.RequestAborted),
                (w, id) => flow.Confirm(w, id, requestId, input.Revision.Value, http.RequestAborted, recoveryOnly: true));
        }
        var cancel = new CancelInput(requestId, input.Revision);
        return await WriteRequest(http, sessions, call, cancel.ExpectedRevision,
            (w, id) => flow.Cancel(w, id, cancel, http.RequestAborted));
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
        CustomerAnswers? answers = null;
        ProductDecision? decision = null;
        try
        {
            var (bytes, length) = await ReadJsonBody(http);
            if (bytes == null) return Failure(http, 400, "invalidRequest");
            var span = bytes.AsSpan(0, length);
            if (recheck)
            {
                string? kind;
                using (var doc = JsonDocument.Parse(bytes.AsMemory(0, length)))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                        !doc.RootElement.TryGetProperty("type", out var typeProp) ||
                        typeProp.ValueKind != JsonValueKind.String)
                        return Failure(http, 400, "invalidRequest");
                    kind = typeProp.GetString();
                }
                var requestId = (string?)http.Request.RouteValues["requestId"];
                if (kind == "productDob")
                {
                    var input = JsonSerializer.Deserialize<ProductDecisionRequest>(span, Input);
                    if (input == null) return Failure(http, 400, "invalidRequest");
                    decision = new(requestId, input.Revision, input.Outcome);
                }
                else if (kind == "customerMatch")
                {
                    var input = JsonSerializer.Deserialize<Recheck>(span, Input);
                    if (input == null) return Failure(http, 400, "invalidRequest");
                    answers = new(null, input.Name, input.BirthDate, input.Revision, requestId);
                }
                else return Failure(http, 400, "invalidRequest");
            }
            else
            {
                var input = JsonSerializer.Deserialize<Initial>(span, Input);
                if (input == null) return Failure(http, 400, "invalidRequest");
                answers = new(input.CustomerId, input.Name, input.BirthDate, null, null);
            }
        }
        catch (JsonException) { return Failure(http, 400, "invalidRequest"); }

        if (decision != null)
        {
            return await WriteRequest(http, sessions, call, decision.ExpectedRevision,
                (w, id) => flow.RecordProductDecision(w, id, decision, http.RequestAborted));
        }

        var rematch = recheck ? Attempt(http, answers!.Revision, AttemptPhase.Reserve) : null;
        if (recheck && rematch == null) return Failure(http, 400, "invalidRequest");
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
                }, rematch));
        }
        catch
        {
            // An uncertain clearance must not leave a usable browser session.
            return await sessions.RecoverClearance(http);
        }
        if (refusal != null) return refusal;
        return await sessions.Check(http, call.Version, null, null,
            new CounterWork(call.Operation, false, (w, id) => flow.Match(w, id, answers!, http.RequestAborted),
                rematch == null ? null : rematch with { Phase = AttemptPhase.Complete }))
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
                "staleContext" or "staleRevision" or "terminalState" or "notReady"
                    or "insufficientStock" or "ruleChanged" or "savePending" or "operationResolved" => 409,
                "invalidInput" or "invalidQuantity" => 422,
                "rateLimited" => 429,
                _ => 503
            };
            return Failure(http, status, outcome.Reason);
        }
        if (outcome.OperationVersion != null) http.Response.Headers["X-Operation-Version"] = outcome.OperationVersion;
        if (outcome.CreatedRequestId != null) http.Response.Headers["X-Operation-Version"] = "0-draft";
        if (outcome.CreatedRequestId is { } id) return Results.Created("/api/v1/prescriptions/" + id, outcome.Body);
        return outcome.Body == null ? null : Results.Ok(outcome.Body);
    }
}
