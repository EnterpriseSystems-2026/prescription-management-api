using System.Globalization;
using System.Text;
using System.Text.Json;
using PrescriptionManagement.Application.Stock;
using PrescriptionManagement.Domain.Stock;

namespace PrescriptionManagement.Application.Customers;

public sealed record CustomerAnswers(string? CustomerId, string? Name, string? BirthDate, int? Revision, string? RequestId);
public sealed record LineEdit(string? RequestId, int? ExpectedRevision, string? MedicineId, int? Units);
public sealed record ProductDecision(string? RequestId, int? ExpectedRevision, string? Outcome);
public sealed record CancelInput(string? RequestId, int? ExpectedRevision);

public sealed partial class CustomerFlow(ICustomerStore db, IStockReader stock, TimeProvider clock, CustomerWindow window,
    ISupplyStore supply)
{
    private long generation;

    public static string Normalise(string name) =>
        string.Join(' ', name.Normalize(NormalizationForm.FormC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static CounterOutcome Reject(string code) => new(null, false, code);

    // GrantSelectionStore holds the staff/session locks in both phases. Persist the empty slot first.
    public async Task<CounterOutcome> Begin(Workspace workspace)
    {
        var slot = await db.Encounter(workspace.SessionId);
        if (slot == null)
        {
            slot = new SessionEncounter { SessionId = workspace.SessionId, ContextVersion = workspace.Version };
            db.Add(slot);
        }
        else
        {
            slot.Clear();
            slot.ContextVersion = workspace.Version;
        }
        generation = slot.LookupGeneration;
        var retry = window.Admit(workspace.StaffId);
        if (retry == 0) return new(null, true, "lookupStarted");
        return new(null, false, "rateLimited", RetryAfter: retry);
    }

    private async Task<DateOnly> Today(string store)
    {
        var zone = await db.StoreZone(store);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById(zone)).DateTime);
    }

    private static bool Terminal(PrescriptionRequest request) =>
        request.State is "cancelled" or "completed" or "refused";

    private static string NextStep(string state, RequestItem? line) => state switch
    {
        "completed" => "receipt",
        "refused" or "cancelled" => "stop",
        "ready" => "confirm",
        "pendingId" => "productDob",
        _ => line == null ? "selectItem" : "matchAgain"
    };

    private static object RequestBody(PrescriptionRequest request, string store, RequestItem? line, string next) => new
    {
        request.RequestId,
        request.CustomerId,
        storeId = store,
        request.Revision,
        request.State,
        line = line == null ? null : new { line.MedicineId, line.Units },
        next,
        receipt = (object?)null
    };

    public async Task<CounterOutcome> Match(Workspace workspace, string assignment, CustomerAnswers input,
        CancellationToken token = default)
    {
        var store = workspace.Stores.Single();
        var slot = await db.Encounter(workspace.SessionId);
        if (slot == null || slot.ContextVersion != workspace.Version || slot.LookupGeneration != generation)
            return Reject("staleContext");

        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 150 ||
            !DateOnly.TryParseExact(input.BirthDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var birth) || birth > await Today(store))
            return Reject("invalidInput");

        PrescriptionRequest? request = null;
        if (input.RequestId != null)
        {
            if (!Identifier.IsValid(input.RequestId) || input.Revision is null or < 1)
                return Reject("invalidInput");
            request = await db.RequestAtLock(input.RequestId);
            if (request == null || request.OpenedBy != assignment)
                return Reject("notFound");
            if (Terminal(request)) return Reject("terminalState");
            if (request.Revision != input.Revision) return Reject("staleRevision");
            if (request.State != "draft") return Reject("notReady");
            if (request.Revision > 1)
            {
                var locked = await db.RequestForUpdate(input.RequestId, false, token);
                if (locked.LockedBusy || locked.OperationPending) return Reject("savePending");
                request = locked.Request;
                if (request == null || request.OpenedBy != assignment) return Reject("notFound");
                if (Terminal(request)) return Reject("terminalState");
                if (request.Revision != input.Revision) return Reject("staleRevision");
                if (request.State != "draft") return Reject("notReady");
            }
        }
        var id = request?.CustomerId ?? input.CustomerId;
        if (!Identifier.IsValid(id)) return Reject("invalidInput");
        var person = await db.CustomerAtLock(id!);
        var valid = person is { Registration: "active" } && person.BirthDate == birth &&
            string.Equals(Normalise(person.FullName), Normalise(input.Name), StringComparison.OrdinalIgnoreCase);
        var now = clock.GetUtcNow().UtcDateTime;
        var opening = request == null;
        if (opening && !valid) return Reject("matchFailed");
        if (request == null)
        {
            request = new PrescriptionRequest
            {
                RequestId = Guid.NewGuid().ToString("N"),
                CustomerId = person!.CustomerId,
                OpenedBy = assignment,
                OpenedAt = now,
                UpdatedAt = now
            };
            db.Add(request);
        }
        var evidence = new Verification
        {
            EventId = Guid.NewGuid().ToString("N"),
            RequestId = request.RequestId,
            CheckedBy = assignment,
            Revision = request.Revision,
            CheckType = "customerMatch",
            Outcome = valid ? "pass" : "fail",
            CheckedAt = now
        };
        db.Add(evidence);
        if (!valid) return Reject("matchFailed");

        RequestItem? line = null;
        var next = "selectItem";
        if (!opening && request.Revision > 1)
        {
            line = await db.Line(request.RequestId, token);
            if (line != null)
            {
                var medicine = await db.MedicineAtLock(line.MedicineId, token);
                if (medicine == null) return Reject("notFound");
                var nextState = medicine.DobCheck ? "pendingId" : "ready";
                if (await db.UpdateRequest(request.RequestId, request.Revision, request.Revision, nextState, now, token) != 1)
                    return Reject("staleRevision");
                request.State = nextState;
                next = nextState == "pendingId" ? "productDob" : "confirm";
            }
        }

        slot.AssignmentId = assignment;
        slot.RequestId = request.RequestId;
        slot.RequestRevision = request.Revision;
        slot.VerificationId = evidence.EventId;
        slot.IdentityVersion = person!.IdentityVersion;
        var body = RequestBody(request, store, line, next);
        return new(body, true, opening ? "draftOpened" : "customerRechecked",
            opening ? request.RequestId : null,
            AuditScope: JsonSerializer.Serialize(new { storeId = store, requestId = request.RequestId, revision = request.Revision }));
    }

    public async Task<CounterOutcome> EditLine(Workspace workspace, string assignment, LineEdit input,
        CancellationToken token = default)
    {
        if (!Identifier.IsValid(input.RequestId)) return Reject("invalidRequest");
        if (input.ExpectedRevision is null or < 1 || !Identifier.IsValid(input.MedicineId))
            return Reject("invalidInput");
        if (input.Units is null or < 1) return Reject("invalidQuantity");

        var store = workspace.Stores.Single();
        var slot = await db.Encounter(workspace.SessionId);
        if (slot == null || slot.RequestId != input.RequestId || slot.ContextVersion != workspace.Version || slot.AssignmentId != assignment)
            return Reject("accessDenied");

        var locked = await db.RequestForUpdate(input.RequestId!, false, token);
        if (locked.LockedBusy || locked.OperationPending) return Reject("savePending");
        var request = locked.Request;
        if (request == null || request.OpenedBy != assignment) return Reject("notFound");
        if (Terminal(request)) return Reject("terminalState");
        if (request.Revision != input.ExpectedRevision) return Reject("staleRevision");

        var person = await db.CustomerAtLock(request.CustomerId);
        if (person is not { Registration: "active" } || person.IdentityVersion != slot.IdentityVersion ||
            request.Revision != slot.RequestRevision ||
            !await db.HasMatch(slot.VerificationId, request.RequestId, request.Revision, assignment))
        {
            slot.Clear();
            return Reject("accessDenied");
        }

        var line = await db.Line(request.RequestId, token);
        if (line != null && line.MedicineId == input.MedicineId && line.Units == input.Units)
        {
            return new(RequestBody(request, store, line, NextStep(request.State, line)), true, "lineUnchanged",
                AuditScope: JsonSerializer.Serialize(new { storeId = store, requestId = request.RequestId, revision = request.Revision }));
        }

        var medicine = await db.MedicineAtLock(input.MedicineId!, token);
        if (medicine == null) return Reject("notFound");

        var now = clock.GetUtcNow().UtcDateTime;
        var storeStock = await stock.ReadAsync(store, input.MedicineId!);
        if (storeStock?.Medicine == null) return Reject("notFound");
        var availability = StockPolicy.Calculate(storeStock.TimeZone, now, storeStock.Lots);
        if (availability == null) return Reject("unavailable");
        if (availability.UsableUnits < input.Units.Value) return Reject("insufficientStock");

        if (request.Revision == int.MaxValue) return Reject("staleRevision");
        var nextRevision = request.Revision + 1;

        if (line == null)
        {
            if (request.State != "draft") return Reject("notReady");
            var nextState = medicine.DobCheck ? "pendingId" : "ready";
            var sourceEventId = slot.VerificationId!;
            var itemId = Guid.NewGuid().ToString("N");
            await db.InsertLine(itemId, request.RequestId, input.MedicineId!, input.Units.Value, token);
            if (await db.UpdateRequest(request.RequestId, request.Revision, nextRevision, nextState, now, token) != 1)
                return Reject("staleRevision");

            var derived = new Verification
            {
                EventId = Guid.NewGuid().ToString("N"),
                RequestId = request.RequestId,
                Revision = nextRevision,
                CheckedBy = assignment,
                CheckedAt = now,
                CheckType = "customerMatch",
                Outcome = "pass"
            };
            db.Add(derived);
            slot.RequestRevision = nextRevision;
            slot.VerificationId = derived.EventId;
            request.Revision = nextRevision;
            request.State = nextState;
            var createdLine = new RequestItem
            {
                ItemId = itemId, RequestId = request.RequestId, MedicineId = input.MedicineId!, Units = input.Units.Value
            };
            return new(RequestBody(request, store, createdLine, nextState == "pendingId" ? "productDob" : "confirm"),
                true, "serverRevalidation",
                AuditScope: JsonSerializer.Serialize(new
                {
                    storeId = store, requestId = request.RequestId, revision = nextRevision, sourceEventId
                }));
        }

        await db.UpdateLine(request.RequestId, input.MedicineId!, input.Units.Value, token);
        if (await db.UpdateRequest(request.RequestId, request.Revision, nextRevision, "draft", now, token) != 1)
            return Reject("staleRevision");
        slot.Clear();
        request.Revision = nextRevision;
        request.State = "draft";
        var updatedLine = new RequestItem
        {
            ItemId = line.ItemId, RequestId = request.RequestId, MedicineId = input.MedicineId!, Units = input.Units.Value
        };
        return new(RequestBody(request, store, updatedLine, "matchAgain"), true, "lineEdited",
            AuditScope: JsonSerializer.Serialize(new { storeId = store, requestId = request.RequestId, revision = nextRevision }));
    }

    public async Task<CounterOutcome> RecordProductDecision(Workspace workspace, string assignment, ProductDecision input,
        CancellationToken token = default)
    {
        if (!Identifier.IsValid(input.RequestId)) return Reject("invalidRequest");
        var outcome = input.Outcome;
        if (input.ExpectedRevision is null or < 1 || outcome is not ("pass" or "fail" or "unavailable"))
            return Reject("invalidInput");

        var store = workspace.Stores.Single();
        var slot = await db.Encounter(workspace.SessionId);
        if (slot == null || slot.RequestId != input.RequestId || slot.ContextVersion != workspace.Version || slot.AssignmentId != assignment)
            return Reject("accessDenied");

        var locked = await db.RequestForUpdate(input.RequestId!, false, token);
        if (locked.LockedBusy || locked.OperationPending) return Reject("savePending");
        var request = locked.Request;
        if (request == null || request.OpenedBy != assignment) return Reject("notFound");
        if (Terminal(request)) return Reject("terminalState");
        if (request.Revision != input.ExpectedRevision) return Reject("staleRevision");
        if (request.State != "pendingId") return Reject("notReady");

        var person = await db.CustomerAtLock(request.CustomerId);
        if (person is not { Registration: "active" } || person.IdentityVersion != slot.IdentityVersion ||
            request.Revision != slot.RequestRevision ||
            !await db.HasMatch(slot.VerificationId, request.RequestId, request.Revision, assignment))
        {
            slot.Clear();
            return Reject("accessDenied");
        }

        var line = await db.Line(request.RequestId, token);
        var medicine = line == null ? null : await db.MedicineAtLock(line.MedicineId, token);
        if (line == null || medicine == null || !medicine.DobCheck) return Reject("ruleChanged");

        var now = clock.GetUtcNow().UtcDateTime;
        var nextState = outcome == "pass" ? "ready" : "refused";
        var evidence = new Verification
        {
            EventId = Guid.NewGuid().ToString("N"),
            RequestId = request.RequestId,
            Revision = request.Revision,
            CheckedBy = assignment,
            CheckedAt = now,
            CheckType = "productDob",
            Outcome = outcome
        };
        db.Add(evidence);
        if (await db.UpdateRequest(request.RequestId, request.Revision, request.Revision, nextState, now, token) != 1)
            return Reject("staleRevision");
        if (outcome != "pass") slot.Clear();
        request.State = nextState;

        return new(RequestBody(request, store, line, nextState == "ready" ? "confirm" : "stop"),
            true, "productDob:" + outcome,
            AuditScope: JsonSerializer.Serialize(new
            {
                storeId = store, requestId = request.RequestId, revision = request.Revision, verificationId = evidence.EventId
            }));
    }

    public async Task<CounterOutcome> GetStatus(Workspace workspace, string assignment, string? requestId,
        CancellationToken token = default)
    {
        if (!Identifier.IsValid(requestId)) return Reject("invalidRequest");
        var locked = await db.RequestForUpdate(requestId!, true, token);
        if (locked.LockedBusy || locked.OperationPending) return Reject("savePending");
        var request = locked.Request;
        if (request == null || request.OpenedBy != assignment) return Reject("notFound");
        if (request.State == "completed")
            return await Confirm(workspace, assignment, request.RequestId, request.Revision, token, recoveryOnly: true, envelope: true);

        var productOutcome = request.State is "ready" or "refused"
            ? await db.ProductOutcome(request.RequestId, request.Revision, token)
            : null;
        return new(new
        {
            request.RequestId,
            request.Revision,
            request.State,
            productOutcome
        }, true, "statusRead", OperationVersion: FormattableString.Invariant($"{locked.Generation}-{request.State}"),
            AuditScope: JsonSerializer.Serialize(new
            {
                storeId = workspace.Stores.Single(), requestId = request.RequestId, revision = request.Revision
            }));
    }

    public async Task<CounterOutcome> Cancel(Workspace workspace, string assignment, CancelInput input,
        CancellationToken token = default)
    {
        if (!Identifier.IsValid(input.RequestId)) return Reject("invalidRequest");
        if (input.ExpectedRevision is null or < 1) return Reject("invalidInput");

        var locked = await db.RequestForUpdate(input.RequestId!, true, token);
        if (locked.LockedBusy || locked.OperationPending) return Reject("savePending");
        var request = locked.Request;
        if (request == null || request.OpenedBy != assignment) return Reject("notFound");
        if (Terminal(request)) return Reject("terminalState");
        if (request.Revision != input.ExpectedRevision) return Reject("staleRevision");

        var now = clock.GetUtcNow().UtcDateTime;
        if (await db.UpdateRequest(request.RequestId, request.Revision, request.Revision, "cancelled", now, token) != 1)
            return Reject("staleRevision");
        var slot = await db.Encounter(workspace.SessionId);
        if (slot?.RequestId == request.RequestId) slot.Clear();

        var line = await db.Line(request.RequestId, token);
        request.State = "cancelled";
        var store = workspace.Stores.Single();
        return new(RequestBody(request, store, line, "stop"), true, "requestCancelled",
            AuditScope: JsonSerializer.Serialize(new { storeId = store, requestId = request.RequestId, revision = request.Revision }));
    }

    private static object Section(DateTime? reviewed, string[] entries) => new
    {
        reviewedAt = reviewed.HasValue ? DateTime.SpecifyKind(reviewed.Value, DateTimeKind.Utc) : (DateTime?)null,
        status = entries.Length > 0 ? "recorded" : reviewed.HasValue ? "reviewedEmpty" : "unknown",
        entries
    };

    public async Task<CounterOutcome> ReadVerified(Workspace workspace, string assignment,
        string requestId, string? customerId, Operation operation, CancellationToken token)
    {
        if (!Identifier.IsValid(requestId) || !Identifier.IsValid(customerId))
            return Reject("invalidRequest");
        var slot = await db.Encounter(workspace.SessionId);
        if (slot?.RequestId != requestId || slot.ContextVersion != workspace.Version || slot.AssignmentId != assignment)
            return Reject("accessDenied");
        var request = await db.RequestAtLock(requestId);
        if (request == null || request.CustomerId != customerId || request.OpenedBy != assignment)
            return Reject("notFound");
        var person = await db.CustomerAtLock(request.CustomerId);
        if (person is not { Registration: "active" } || person.IdentityVersion != slot.IdentityVersion ||
            Terminal(request) || request.Revision != slot.RequestRevision ||
            !await db.HasMatch(slot.VerificationId, requestId, request.Revision, assignment))
        {
            slot.Clear();
            return Reject("accessDenied");
        }
        if (operation == Operation.MedicationHistory)
        {
            var history = await MedicationHistory.Read(db, person, token);
            return history == null ? Reject("unavailable")
                : new CounterOutcome(history, true, "historyRead");
        }
        if (operation != Operation.Customer) return Reject("accessDenied");
        var today = await Today(workspace.Stores.Single());
        var age = today.Year - person.BirthDate.Year;
        if (today < person.BirthDate.AddYears(age)) age--;
        var (allergies, conditions) = await db.Profile(request.CustomerId);
        return new(new
        {
            person.CustomerId,
            name = person.FullName,
            person.BirthDate,
            person.Address,
            age,
            active = true,
            allergies = Section(person.AllergyReviewedAt, allergies),
            conditions = Section(person.ConditionReviewedAt, conditions)
        }, true, "profileRead");
    }
}
