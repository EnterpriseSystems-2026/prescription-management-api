namespace PrescriptionManagement.Application.Customers;

public enum AttemptPhase { Reserve, Complete, Inspect, Fence }
public sealed record CounterAttempt(string RequestId, Guid Id, long Generation, string State,
    int Revision, AttemptPhase Phase);

public sealed record CounterWork(Operation Operation, bool Clearance,
    Func<Workspace, string, Task<CounterOutcome>> Run, CounterAttempt? Attempt = null,
    Func<Workspace, string, Task<CounterOutcome>>? RecoverCompleted = null);

public sealed record CounterOutcome(object? Body, bool Success, string Reason,
    string? CreatedRequestId = null, int RetryAfter = 0, string? AuditScope = null, string? OperationVersion = null);
