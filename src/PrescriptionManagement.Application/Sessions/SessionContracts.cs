using PrescriptionManagement.Application.Customers;
using PrescriptionManagement.Application.Stock;

namespace PrescriptionManagement.Application.Sessions;

public interface ISessionSecurity
{
    string Normalise(string username);
    bool Verify(StaffAccount? account, string password);
    string Issue(string stamp);
    bool MatchesStamp(string ticket, string? stamp);
}

public interface IAuditWriter
{
    Task<bool> Write(string reference, string action, string outcome, string reason, string? actor,
        string? role = null, string? scopeSnapshot = null);
}

public interface ISessionStore
{
    Task<StaffAccount?> Account(string login);
    Task<Staff?> StaffFor(string? identity);
    Task<StaffSession?> Find(byte[] digest);
    Task<string?> ActiveStamp(string staffId);
    Task<object?> Replace(StaffSession session, Staff staff, byte[]? previousDigest, string reference);
    Task Revoke(StaffSession row, DateTime now);
    void Detach(StaffSession row);
    void Reset();
}

public interface IGrantSelection
{
    Task<SelectionResult> Apply(SelectionKey key, string reference, string[]? requested,
        byte[]? replacement, SessionAccess? access = null);
}

public enum SelectionResult { Current, Changed, Invalid, Stale, Inactive, Cleared, AuditUnavailable, Uncertain }

public sealed record SelectionKey(string StaffId, string SessionId, byte[] Digest, long Version);

public sealed class SessionAccess(string stamp, int idleMinutes, Operation? operation,
    Func<Task<AccessTarget>>? resolve)
{
    public string Stamp => stamp;
    public int IdleMinutes => idleMinutes;
    public Operation? Operation => operation;
    public Func<Task<AccessTarget>>? Resolve => resolve;
    public AuthorisedScope? Scope { get; set; }
    public object? View { get; set; }
    public CounterWork? Work { get; init; }
    public Func<Task<AuditPage>>? Audit { get; init; }
    public Func<Workspace, Task<ReportPage?>>? Report { get; init; }
    public ReportPage? ReportPage { get; set; }
    public AuditPage? Page { get; set; }
    public string? MedicineId { get; init; }
    public StockResult? Stock { get; set; }
    public CounterOutcome? Response { get; set; }
}
