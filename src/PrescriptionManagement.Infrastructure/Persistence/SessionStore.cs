using Microsoft.EntityFrameworkCore;

namespace PrescriptionManagement.Infrastructure.Persistence;

internal sealed class SessionStore(PrescriptionContext db, IAuditWriter audit) : ISessionStore
{
    public Task<StaffAccount?> Account(string login) =>
        db.Set<StaffAccount>().AsNoTracking().SingleOrDefaultAsync(x => x.NormalizedUserName == login);

    public Task<Staff?> StaffFor(string? identity) =>
        db.Set<Staff>().AsNoTracking().SingleOrDefaultAsync(x => x.IdentityRef == identity);

    public Task<StaffSession?> Find(byte[] digest) =>
        db.Set<StaffSession>().SingleOrDefaultAsync(x => x.TicketDigest == digest);

    public async Task<string?> ActiveStamp(string staffId)
    {
        var staff = await db.Set<Staff>().AsNoTracking().SingleAsync(x => x.StaffId == staffId);
        return await db.Set<StaffAccount>().Where(x => x.IdentityRef == staff.IdentityRef && x.Enabled)
            .Select(x => x.SecurityStamp).SingleOrDefaultAsync();
    }

    public void Detach(StaffSession row) => db.Entry(row).State = EntityState.Detached;
    public void Reset() => db.ChangeTracker.Clear();

    public async Task<object?> Replace(StaffSession session, Staff staff, byte[]? previousDigest, string reference)
    {
        var now = session.LastSeen;
        await using var transaction = await db.Database.BeginTransactionAsync();
        var previous = previousDigest == null ? null : await Find(previousDigest);
        if (previous is { RevokedAt: null })
        {
            previous.RevokedAt = now;
            (await db.Set<SessionEncounter>().FindAsync(previous.SessionId))?.Clear();
        }
        var view = await Describe(session, staff, now);
        db.Add(session);
        if (!await audit.Write(reference, "login", "success", "verified", staff.StaffId))
            return null;
        await transaction.CommitAsync();
        return view;
    }

    public async Task Revoke(StaffSession row, DateTime now)
    {
        // Commit invalidation independently so an audit failure cannot restore access.
        row.RevokedAt = now;
        await db.SaveChangesAsync();
        (await db.Set<SessionEncounter>().FindAsync(row.SessionId))?.Clear();
        await db.SaveChangesAsync();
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
