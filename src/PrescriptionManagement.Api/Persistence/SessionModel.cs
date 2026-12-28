namespace PrescriptionManagement.Api.Persistence;

public sealed class Staff
{
    public required string StaffId { get; set; }
    public required string IdentityRef { get; set; }
    public required string DisplayName { get; set; }
}

public sealed class Store
{
    public required string StoreId { get; set; }
    public required string StoreName { get; set; }
    public required string TimeZone { get; set; }
}

public sealed class StaffAssignment
{
    public required string AssignmentId { get; set; }
    public required string StaffId { get; set; }
    public required string StoreId { get; set; }
    public required string Role { get; set; }
    public required DateTime ActiveFrom { get; set; }
    public DateTime? ActiveUntil { get; set; }
}

public sealed class OrganisationGrant
{
    public required string GrantId { get; set; }
    public required string StaffId { get; set; }
    public required DateTime ActiveFrom { get; set; }
    public DateTime? ActiveUntil { get; set; }
}

public sealed class StaffSession
{
    public required string SessionId { get; set; }
    public required string StaffId { get; set; }
    public string? GrantId { get; set; }
    public string SelectedRole { get; set; } = "none";
    public required byte[] TicketDigest { get; set; }
    public required DateTime LastSeen { get; set; }
    public required DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public long ContextVersion { get; set; } = 1;
}

public sealed class SessionAssignment
{
    public required string SessionId { get; set; }
    public required string AssignmentId { get; set; }
    public required string StaffId { get; set; }
    public required string Role { get; set; }
}

public sealed class AuditEvent
{
    public required string EventId { get; set; }
    public required DateTime AtUtc { get; set; }
    public string? ActorStaffId { get; set; }
    public string? EffectiveRole { get; set; }
    public string? ScopeSnapshot { get; set; }
    public required string Action { get; set; }
    public required string Outcome { get; set; }
    public required string Reason { get; set; }
    public string? TargetRef { get; set; }
    public required string CorrelationId { get; set; }
}
