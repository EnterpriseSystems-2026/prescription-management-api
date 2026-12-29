namespace PrescriptionManagement.Api.Authentication;

public enum Operation
{
    Unclassified, Availability, Inventory, PrescriptionReport, Audit,
    OpenPrescription, ManagePrescription, Customer, MedicationHistory
}

// The owning service resolves these values from stored resources, never from caller claims.
public sealed record Encounter(string SessionId, long Version, string StoreId, string RequestId,
    string CustomerId, int Revision);

public sealed record AccessTarget(string[] Stores, string? OwnerStore = null,
    string? RequestId = null, string? CustomerId = null, int Revision = 0, Encounter? Match = null);

public sealed record WorkspacePolicy(Operation Operation, Func<HttpContext, Task<AccessTarget>> Resolve)
{
    internal string? MedicineId { get; init; }
}

public sealed record Workspace(string SessionId, string StaffId, long Version, string Role, string[] Stores)
{
    public bool Allows(Operation operation) => operation switch
    {
        Operation.Availability => Role is "counter" or "inventory" or "manager" or "administrator",
        Operation.Inventory => Role is "inventory" or "manager" or "administrator",
        Operation.PrescriptionReport => Role is "manager" or "administrator",
        Operation.Audit => Role == "administrator",
        Operation.OpenPrescription or Operation.ManagePrescription or Operation.Customer
            or Operation.MedicationHistory => Role == "counter",
        _ => false
    };
    // Only this returned subset may be used for filters, counts and pagination.
    public string[]? Scope(Operation operation, AccessTarget target)
    {
        var admin = Role == "administrator";
        if (!Allows(operation) || (Role is "inventory" or "counter" && Stores.Length != 1)) return null;
        if (operation == Operation.Audit) return target.Stores.Length == 0 ? [] : null;

        // For organisation-wide queries the resolver supplies the actual store catalogue.
        var requested = target.Stores.Length == 0 ? Stores : target.Stores;
        if (requested.Length == 0 || requested.Any(string.IsNullOrWhiteSpace) ||
            (!admin && requested.Any(s => !Stores.Contains(s))) ||
            (target.OwnerStore != null && !requested.Contains(target.OwnerStore))) return null;
        if (operation is Operation.Availability or Operation.Inventory or Operation.OpenPrescription)
            return requested.Length == 1 ? requested : null;
        if (operation == Operation.PrescriptionReport) return requested.Distinct().ToArray();
        if (requested.Length != 1 || target.OwnerStore != requested[0] ||
            string.IsNullOrWhiteSpace(target.RequestId)) return null;
        if (operation == Operation.ManagePrescription) return requested;
        return target.Revision > 0 && !string.IsNullOrWhiteSpace(target.CustomerId) &&
            target.Match == new Encounter(SessionId, Version, requested[0], target.RequestId,
                target.CustomerId, target.Revision) ? requested : null;
    }
}

public sealed record AuthorisedScope(Workspace Workspace, string[] Stores);
