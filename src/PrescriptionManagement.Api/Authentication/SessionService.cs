using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PrescriptionManagement.Api.Persistence;
using static PrescriptionManagement.Api.Authentication.SessionEndpoints;

namespace PrescriptionManagement.Api.Authentication;

public sealed class AuditWriter(PrescriptionContext db, TimeProvider clock, ILogger<AuditWriter> log)
{
    public async Task<bool> Write(string reference, string action, string outcome, string reason, string? actor,
        string? role = null, string? scopeSnapshot = null)
    {
        db.Add(new AuditEvent
        {
            EventId = Guid.NewGuid().ToString("N"),
            AtUtc = clock.GetUtcNow().UtcDateTime,
            ActorStaffId = actor,
            Action = action,
            Outcome = outcome,
            Reason = reason,
            CorrelationId = reference,
            EffectiveRole = role,
            ScopeSnapshot = scopeSnapshot
        });
        try
        {
            await db.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateException)
        {
            log.LogError("Audit persistence failed. Reconcile {Reference}", reference);
            return false;
        }
    }
}

public sealed class SessionService(PrescriptionContext db, TimeProvider clock, SessionLimits limits,
    CredentialVerifier verifier, Admission throttle, IDataProtectionProvider keys, AuditWriter audit, GrantSelectionStore selections)
{
    private readonly IDataProtector tickets = keys.CreateProtector("Drugs4U.StaffSession.v1");
    private static readonly CookieOptions Options = new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Lax,
        Path = "/"
    };
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private static byte[] Digest(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    public async Task<IResult> Login(HttpContext http, string username, string password)
    {
        var login = new UpperInvariantLookupNormalizer().NormalizeName(username.Trim())!;
        var source = http.Connection.RemoteIpAddress?.ToString() ?? "local";
        var retry = throttle.Enter(login, source, out var success);
        if (retry > 0)
        {
            http.Response.Headers.RetryAfter = retry.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await audit.Write(http.TraceIdentifier, "login", "denied", "rateLimited", null);
            return Failure(http, 429, "rateLimited");
        }

        var account = await db.Set<StaffAccount>().AsNoTracking().SingleOrDefaultAsync(x => x.NormalizedUserName == login);
        var valid = verifier.Verify(account, password);
        var identity = account?.IdentityRef;
        var staff = await db.Set<Staff>().AsNoTracking().SingleOrDefaultAsync(x => x.IdentityRef == identity);
        if (!valid || staff == null || account == null || string.IsNullOrWhiteSpace(account.SecurityStamp))
        {
            await audit.Write(http.TraceIdentifier, "login", "denied", "invalidCredentials", staff?.StaffId);
            return Failure(http, 401, "unauthenticated");
        }

        var now = Now;
        var ticket = tickets.Protect(Guid.NewGuid().ToString("N") + account.SecurityStamp);
        var session = new StaffSession
        {
            SessionId = Guid.NewGuid().ToString("N"),
            StaffId = staff.StaffId,
            TicketDigest = Digest(ticket),
            LastSeen = now,
            ExpiresAt = now.AddMinutes(limits.AbsoluteMinutes)
        };
        await using var transaction = await db.Database.BeginTransactionAsync();
        var previous = await Find(http);
        if (previous is { RevokedAt: null })
        {
            previous.RevokedAt = now;
            (await db.Set<SessionEncounter>().FindAsync(previous.SessionId))?.Clear();
        }
        var view = await Describe(session, staff, now);
        db.Add(session);
        if (!await audit.Write(http.TraceIdentifier, "login", "success", "verified", staff.StaffId))
            return Failure(http, 503, "auditUnavailable");
        await transaction.CommitAsync();
        success();
        http.Response.Cookies.Append(Cookie, ticket, Options);
        return Results.Ok(view);
    }

    private async Task<StaffSession?> Find(HttpContext http)
    {
        var value = http.Request.Cookies[Cookie];
        if (value is not { Length: > 0 and <= 2048 }) return null;
        var digest = Digest(value);
        return await db.Set<StaffSession>().SingleOrDefaultAsync(x => x.TicketDigest == digest);
    }

    private bool MatchesStamp(string ticket, string? stamp)
    {
        if (string.IsNullOrWhiteSpace(stamp)) return false;
        try
        {
            var payload = tickets.Unprotect(ticket);
            return payload.Length > 32 && payload[32..] == stamp;
        }
        catch (CryptographicException) { return false; }
    }

    private bool Expired(StaffSession session, DateTime now) =>
        session.ExpiresAt <= now || session.LastSeen.AddMinutes(limits.IdleMinutes) <= now;

    public async Task<IResult> Read(HttpContext http) =>
        await Check(http, null, null, null) ?? Failure(http, 503, "unavailable");

    internal async Task<IResult?> Check(HttpContext http, int? version, string[]? choice, WorkspacePolicy? policy,
        CounterWork? work = null)
    {
        var row = await Find(http);
        if (row == null || row.RevokedAt != null) return Failure(http, 401, "unauthenticated");
        var staff = await db.Set<Staff>().AsNoTracking().SingleAsync(x => x.StaffId == row.StaffId);
        var stamp = await db.Set<StaffAccount>().Where(x => x.IdentityRef == staff.IdentityRef && x.Enabled)
            .Select(x => x.SecurityStamp).SingleOrDefaultAsync();
        if (Expired(row, Now) || !MatchesStamp(http.Request.Cookies[Cookie]!, stamp))
        {
            await Revoke(http, row, Expired(row, Now) ? "expired" : "invalidated");
            return Failure(http, 401, "unauthenticated");
        }

        var ticket = choice == null ? null : tickets.Protect(Guid.NewGuid().ToString("N") + stamp);
        var key = new SelectionKey(row.StaffId, row.SessionId, row.TicketDigest, version ?? row.ContextVersion);
        db.Entry(row).State = EntityState.Detached;
        var access = new SessionAccess(stamp!, limits.IdleMinutes, work?.Operation ?? policy?.Operation,
            policy == null ? null : () => policy.Resolve(http))
        { Work = work, MedicineId = policy?.MedicineId };
        var result = await selections.Apply(key, http.TraceIdentifier, choice, ticket == null ? null : Digest(ticket), access);
        switch (result)
        {
            case SelectionResult.Changed:
                http.Response.Cookies.Append(Cookie, ticket!, Options);
                return Results.Ok(access.View);
            case SelectionResult.Current:
                if (work != null) return access.Response;
                if (policy == null) return Results.Ok(access.View);
                if (access.Scope == null) return Failure(http, 403, "accessDenied");
                if (access.MedicineId != null)
                {
                    if (access.Stock == null) return Failure(http, 503, "unavailable");
                    if (access.Stock.Error is { } error) return Failure(http, access.Stock.Status, error);
                    http.Features.Set(access.Stock);
                }
                http.Features.Set(access.Scope);
                return null;
            case SelectionResult.Uncertain: return Failure(http, 503, "outcomeUnknown");
            case SelectionResult.Cleared: return Failure(http, 403, "contextRevoked");
            case SelectionResult.Stale: return Failure(http, 409, "staleContext");
            case SelectionResult.Inactive: return Failure(http, 401, "unauthenticated");
            case SelectionResult.AuditUnavailable: return Failure(http, 503, "auditUnavailable");
            default: return Failure(http, 403, "accessDenied");
        }
    }

    internal async Task<IResult> RecoverClearance(HttpContext http)
    {
        // The failed lookup transaction has been disposed. Revoke independently if storage is reachable.
        try
        {
            db.ChangeTracker.Clear();
            var row = await Find(http);
            if (row is { RevokedAt: null }) await Revoke(http, row, "clearanceFailed");
        }
        catch (Exception)
        {
            http.RequestServices.GetRequiredService<ILogger<SessionService>>()
                .LogError("Reconcile failed encounter clearance {Reference}", http.TraceIdentifier);
        }
        http.Response.Cookies.Delete(Cookie, Options);
        return Failure(http, 503, "unavailable");
    }

    public async Task<IResult> Logout(HttpContext http)
    {
        var row = await Find(http);
        if (row == null || row.RevokedAt != null) return Failure(http, 401, "unauthenticated");
        var expired = Expired(row, Now);
        await Revoke(http, row, expired ? "expired" : "logout");
        return expired ? Failure(http, 401, "unauthenticated") : Results.NoContent();
    }

    private async Task Revoke(HttpContext http, StaffSession row, string reason)
    {
        // Commit invalidation independently so an audit failure cannot restore access.
        row.RevokedAt = Now;
        await db.SaveChangesAsync();
        (await db.Set<SessionEncounter>().FindAsync(row.SessionId))?.Clear();
        await db.SaveChangesAsync();
        http.Response.Cookies.Delete(Cookie, Options);
        await audit.Write(http.TraceIdentifier, "session", "revoked", reason, row.StaffId);
    }

    private sealed record Grant(string GrantId, string Role, string? StoreId);
    private async Task<object> Describe(StaffSession row, Staff staff, DateTime now)
    {
        var grants = await db.Set<StaffAssignment>()
            .Where(x => x.StaffId == staff.StaffId && x.ActiveFrom <= now &&
                        (x.ActiveUntil == null || now < x.ActiveUntil))
            .OrderBy(x => x.AssignmentId).Take(101)
            .Select(x => new Grant(x.AssignmentId, x.Role, x.StoreId)).ToListAsync();
        grants.AddRange(await db.Set<OrganisationGrant>()
            .Where(x => x.StaffId == staff.StaffId && x.ActiveFrom <= now &&
                        (x.ActiveUntil == null || now < x.ActiveUntil))
            .OrderBy(x => x.GrantId).Take(101)
            .Select(x => new Grant(x.GrantId, "administrator", null)).ToListAsync());
        if (grants.Count > 100 || grants.Select(g => g.GrantId).Distinct().Count() != grants.Count)
            throw new InvalidOperationException("Ambiguous or oversized grant set.");
        return new
        {
            staff.StaffId,
            staff.DisplayName,
            row.ContextVersion,
            grants,
            active = Array.Empty<string>(),
            expiresAt = DateTime.SpecifyKind(row.ExpiresAt, DateTimeKind.Utc)
        };
    }
}
