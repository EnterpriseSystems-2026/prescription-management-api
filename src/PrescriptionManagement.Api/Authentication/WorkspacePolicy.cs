namespace PrescriptionManagement.Api.Authentication;

public sealed record WorkspacePolicy(Operation Operation, Func<HttpContext, Task<AccessTarget>> Resolve)
{
    internal Func<Workspace, Task<ReportPage?>>? Report { get; init; }
    internal Func<Task<AuditPage>>? Audit { get; init; }
    internal string? MedicineId { get; init; }
}
