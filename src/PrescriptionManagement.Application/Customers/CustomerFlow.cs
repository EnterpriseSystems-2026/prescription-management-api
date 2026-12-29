using System.Globalization;
using System.Text;

namespace PrescriptionManagement.Application.Customers;

public sealed record CustomerAnswers(string? CustomerId, string? Name, string? BirthDate, int? Revision, string? RequestId);

public sealed class CustomerFlow(ICustomerStore db, TimeProvider clock, CustomerWindow window)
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

    public async Task<CounterOutcome> Match(Workspace workspace, string assignment, CustomerAnswers input)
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
            // Customer rechecks are currently restricted to drafts.
            if (request.State != "draft") return Reject("notReady");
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
        return new(body, true, opening ? "draftOpened" : "customerRechecked", opening ? request.RequestId : null);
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
