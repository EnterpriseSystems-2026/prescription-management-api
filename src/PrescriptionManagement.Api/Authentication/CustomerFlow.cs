using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PrescriptionManagement.Api.Persistence;
using static PrescriptionManagement.Api.Authentication.SessionEndpoints;

namespace PrescriptionManagement.Api.Authentication;

internal sealed record CustomerAnswers(string? CustomerId, string? Name, string? BirthDate, int? Revision, string? RequestId);

internal sealed class CustomerFlow(PrescriptionContext db, TimeProvider clock, CustomerWindow window)
{
    private long generation;

    internal static string Normalise(string name) =>
        string.Join(' ', name.Normalize(NormalizationForm.FormC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static CounterOutcome Reject(HttpContext http, int status, string code) =>
        new(Failure(http, status, code), false, code);

    // GrantSelectionStore holds the staff/session locks in both phases. Persist the empty slot first.
    public async Task<CounterOutcome> Begin(HttpContext http, Workspace workspace)
    {
        var slot = await db.Set<SessionEncounter>().FindAsync(workspace.SessionId);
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
        http.Response.Headers.RetryAfter = retry.ToString(CultureInfo.InvariantCulture);
        return Reject(http, 429, "rateLimited");
    }

    private async Task<DateOnly> Today(string store)
    {
        var zone = await db.Set<Store>().Where(x => x.StoreId == store).Select(x => x.TimeZone).SingleAsync();
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById(zone)).DateTime);
    }

    private async Task<Customer?> CustomerAtLock(string id) =>
        (await db.Set<Customer>().FromSql($"SELECT * FROM customers WHERE customer_id = {id} FOR SHARE")
            .AsNoTracking().ToListAsync()).SingleOrDefault();

    private async Task<PrescriptionRequest?> RequestAtLock(string id) =>
        (await db.Set<PrescriptionRequest>().FromSql($"SELECT * FROM prescription_requests WHERE request_id = {id} FOR SHARE")
            .AsNoTracking().ToListAsync()).SingleOrDefault();

    private static bool Terminal(PrescriptionRequest request) =>
        request.State is "cancelled" or "completed" or "refused";

    public async Task<CounterOutcome> Match(HttpContext http, Workspace workspace, string assignment, CustomerAnswers input)
    {
        var store = workspace.Stores.Single();
        var slot = await db.Set<SessionEncounter>().FindAsync(workspace.SessionId);
        if (slot == null || slot.ContextVersion != workspace.Version || slot.LookupGeneration != generation)
            return Reject(http, 409, "staleContext");

        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 150 ||
            !DateOnly.TryParseExact(input.BirthDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var birth) || birth > await Today(store))
            return Reject(http, 422, "invalidInput");

        PrescriptionRequest? request = null;
        if (input.RequestId != null)
        {
            if (!GrantMaintenance.IsIdentifier(input.RequestId) || input.Revision is null or < 1)
                return Reject(http, 422, "invalidInput");
            request = await RequestAtLock(input.RequestId);
            if (request == null || request.OpenedBy != assignment)
                return Reject(http, 404, "notFound");
            if (Terminal(request)) return Reject(http, 409, "terminalState");
            if (request.Revision != input.Revision) return Reject(http, 409, "staleRevision");
            // Until line persistence exists we can only represent an empty draft.
            if (request.State != "draft") return Reject(http, 409, "notReady");
        }
        var id = request?.CustomerId ?? input.CustomerId;
        if (!GrantMaintenance.IsIdentifier(id)) return Reject(http, 422, "invalidInput");
        var person = await CustomerAtLock(id!);
        var valid = person is { Registration: "active" } && person.BirthDate == birth &&
            string.Equals(Normalise(person.FullName), Normalise(input.Name), StringComparison.OrdinalIgnoreCase);
        var now = clock.GetUtcNow().UtcDateTime;
        var opening = request == null;
        if (opening && !valid) return Reject(http, 403, "matchFailed");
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
        if (!valid) return Reject(http, 403, "matchFailed");
        slot.AssignmentId = assignment;
        slot.RequestId = request.RequestId;
        slot.RequestRevision = request.Revision;
        slot.VerificationId = evidence.EventId;
        slot.IdentityVersion = person!.IdentityVersion;
        var body = new
        {
            request.RequestId,
            request.CustomerId,
            storeId = store,
            request.Revision,
            request.State,
            line = (object?)null,
            next = "selectItem",
            receipt = (object?)null
        };
        return new(opening ? Results.Created("/api/v1/prescriptions/" + request.RequestId, body) : Results.Ok(body),
            true, opening ? "draftOpened" : "customerRechecked");
    }

    private static object Section(DateTime? reviewed, string[] entries) => new
    {
        reviewedAt = reviewed.HasValue ? DateTime.SpecifyKind(reviewed.Value, DateTimeKind.Utc) : (DateTime?)null,
        status = entries.Length > 0 ? "recorded" : reviewed.HasValue ? "reviewedEmpty" : "unknown",
        entries
    };

    public async Task<CounterOutcome> ReadVerified(HttpContext http, Workspace workspace, string assignment,
        string requestId, string? customerId, Operation operation)
    {
        if (!GrantMaintenance.IsIdentifier(requestId) || !GrantMaintenance.IsIdentifier(customerId))
            return Reject(http, 400, "invalidRequest");
        var slot = await db.Set<SessionEncounter>().FindAsync(workspace.SessionId);
        if (slot?.RequestId != requestId || slot.ContextVersion != workspace.Version || slot.AssignmentId != assignment)
            return Reject(http, 403, "accessDenied");
        var request = await RequestAtLock(requestId);
        if (request == null || request.CustomerId != customerId || request.OpenedBy != assignment)
            return Reject(http, 404, "notFound");
        var person = await CustomerAtLock(request.CustomerId);
        if (person is not { Registration: "active" } || person.IdentityVersion != slot.IdentityVersion ||
            Terminal(request) || request.Revision != slot.RequestRevision ||
            !await db.Set<Verification>().AnyAsync(x => x.EventId == slot.VerificationId &&
                x.RequestId == requestId && x.Revision == request.Revision && x.CheckedBy == assignment &&
                x.CheckType == "customerMatch" && x.Outcome == "pass"))
        {
            slot.Clear();
            return Reject(http, 403, "accessDenied");
        }
        if (operation == Operation.MedicationHistory)
        {
            var history = await MedicationHistory.Read(db, person, http.RequestAborted);
            return history == null ? Reject(http, 503, "unavailable")
                : new CounterOutcome(Results.Ok(history), true, "historyRead");
        }
        if (operation != Operation.Customer) return Reject(http, 403, "accessDenied");
        var today = await Today(workspace.Stores.Single());
        var age = today.Year - person.BirthDate.Year;
        if (today < person.BirthDate.AddYears(age)) age--;
        var allergies = await db.Set<Allergy>().Where(x => x.CustomerId == customerId)
            .OrderBy(x => x.AllergyId).Select(x => x.Substance).ToArrayAsync();
        var conditions = await db.Set<CustomerCondition>().Where(x => x.CustomerId == customerId)
            .OrderBy(x => x.ConditionId).Select(x => x.Description).ToArrayAsync();
        return new(Results.Ok(new
        {
            person.CustomerId,
            name = person.FullName,
            person.BirthDate,
            person.Address,
            age,
            active = true,
            allergies = Section(person.AllergyReviewedAt, allergies),
            conditions = Section(person.ConditionReviewedAt, conditions)
        }), true, "profileRead");
    }
}
