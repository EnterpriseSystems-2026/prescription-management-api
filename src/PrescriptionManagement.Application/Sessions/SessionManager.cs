using System.Security.Cryptography;
using System.Text;
using PrescriptionManagement.Application.Customers;

namespace PrescriptionManagement.Application.Sessions;

public sealed record LoginResult(object? View = null, string? Ticket = null, string? Error = null, int RetryAfter = 0);
public sealed record SessionDecision(SelectionResult Result, SessionAccess? Access = null, string? Ticket = null, bool ClearTicket = false);

public sealed class SessionManager(ISessionStore store, TimeProvider clock, SessionLimits limits,
    ISessionSecurity security, Admission throttle, IAuditWriter audit, IGrantSelection selections)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private static byte[] Digest(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    private static byte[]? Previous(string? ticket) => ticket is { Length: > 0 and <= 2048 } ? Digest(ticket) : null;

    private async Task<StaffSession?> Find(string? ticket) =>
        Previous(ticket) is { } digest ? await store.Find(digest) : null;

    public async Task<LoginResult> Login(string username, string password, string source, string reference, string? previous)
    {
        var login = security.Normalise(username);
        var retry = throttle.Enter(login, source, out var success);
        if (retry > 0)
        {
            await audit.Write(reference, "login", "denied", "rateLimited", null);
            return new(Error: "rateLimited", RetryAfter: retry);
        }

        var account = await store.Account(login);
        var valid = security.Verify(account, password);
        var identity = account?.IdentityRef;
        var staff = await store.StaffFor(identity);
        if (!valid || staff == null || account == null || string.IsNullOrWhiteSpace(account.SecurityStamp))
        {
            await audit.Write(reference, "login", "denied", "invalidCredentials", staff?.StaffId);
            return new(Error: "unauthenticated");
        }

        var now = Now;
        var ticket = security.Issue(account.SecurityStamp);
        var session = new StaffSession
        {
            SessionId = Guid.NewGuid().ToString("N"),
            StaffId = staff.StaffId,
            TicketDigest = Digest(ticket),
            LastSeen = now,
            ExpiresAt = now.AddMinutes(limits.AbsoluteMinutes)
        };
        var view = await store.Replace(session, staff, Previous(previous), reference);
        if (view == null) return new(Error: "auditUnavailable");
        success();
        return new(view, ticket);
    }

    private bool Expired(StaffSession session, DateTime now) =>
        session.ExpiresAt <= now || session.LastSeen.AddMinutes(limits.IdleMinutes) <= now;

    public async Task<SessionDecision> Check(string? current, string reference, int? version, string[]? choice,
        Operation? operation, Func<Task<AccessTarget>>? resolve, string? medicineId, CounterWork? work,
        Func<Task<AuditPage>>? audit = null, Func<Workspace, Task<ReportPage?>>? report = null)
    {
        var row = await Find(current);
        if (row == null || row.RevokedAt != null) return new(SelectionResult.Inactive);
        var stamp = await store.ActiveStamp(row.StaffId);
        var expired = Expired(row, Now);
        if (expired || !security.MatchesStamp(current!, stamp))
        {
            await Revoke(reference, row, expired ? "expired" : "invalidated");
            return new(SelectionResult.Inactive, ClearTicket: true);
        }

        var ticket = choice == null ? null : security.Issue(stamp!);
        var key = new SelectionKey(row.StaffId, row.SessionId, row.TicketDigest, version ?? row.ContextVersion);
        store.Detach(row);
        var access = new SessionAccess(stamp!, limits.IdleMinutes, work?.Operation ?? operation, resolve)
        { Work = work, Audit = audit, Report = report, MedicineId = medicineId };
        var result = await selections.Apply(key, reference, choice, ticket == null ? null : Digest(ticket), access);
        return new(result, access, result == SelectionResult.Changed ? ticket : null);
    }

    public async Task RecoverClearance(string? ticket, string reference)
    {
        store.Reset();
        var row = await Find(ticket);
        if (row is { RevokedAt: null }) await Revoke(reference, row, "clearanceFailed");
    }

    public async Task<LogoutResult> Logout(string? ticket, string reference)
    {
        var row = await Find(ticket);
        if (row == null || row.RevokedAt != null) return LogoutResult.Inactive;
        var expired = Expired(row, Now);
        await Revoke(reference, row, expired ? "expired" : "logout");
        return expired ? LogoutResult.Expired : LogoutResult.Revoked;
    }

    private async Task Revoke(string reference, StaffSession row, string reason)
    {
        await store.Revoke(row, Now);
        await audit.Write(reference, "session", "revoked", reason, row.StaffId);
    }
}

public enum LogoutResult { Inactive, Expired, Revoked }
