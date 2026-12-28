namespace PrescriptionManagement.Api.Persistence;

// Local Identity credentials. No password or login name belongs on Staff or AuditEvent.
public sealed class StaffAccount
{
    public required string IdentityRef { get; set; }
    public required string NormalizedUserName { get; set; }
    public required string PasswordHash { get; set; }
    public required string SecurityStamp { get; set; }
    public bool Enabled { get; set; }
}
