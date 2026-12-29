namespace PrescriptionManagement.Api.Authentication;

public sealed record WorkspacePolicy(Operation Operation, Func<HttpContext, Task<AccessTarget>> Resolve)
{
    internal string? MedicineId { get; init; }
}
