namespace PrescriptionManagement.Application.Customers;

public sealed record CounterWork(Operation Operation, bool Clearance,
    Func<Workspace, string, Task<CounterOutcome>> Run);

public sealed record CounterOutcome(object? Body, bool Success, string Reason,
    string? CreatedRequestId = null, int RetryAfter = 0, string? AuditScope = null);
