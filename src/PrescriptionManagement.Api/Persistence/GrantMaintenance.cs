using System.Data;
using Microsoft.EntityFrameworkCore;

namespace PrescriptionManagement.Api.Persistence;

public sealed record GrantPeriod(string Id, string StaffId, string Role, string? StoreId,
    DateTime From, DateTime? Until);

// Privileged provisioning only. Never register this writer with the runtime login.
public sealed class GrantMaintenance(PrescriptionContext db)
{
    private static bool IsInstant(DateTime value) =>
        value.Kind == DateTimeKind.Utc && value.Year >= 1000 && value.Ticks % 10 == 0;

    // Provision only references that the workspace contract can round-trip.
    internal static bool IsIdentifier(string? value) =>
        value is { Length: >= 1 and <= 64 } && char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    public async Task<bool> AddAsync(GrantPeriod period)
    {
        var organisation = period.Role == "administrator";
        if (!IsInstant(period.From) || period.Until is DateTime end && (!IsInstant(end) || end <= period.From)
            || !IsIdentifier(period.Id) || !IsIdentifier(period.StaffId)
            || (organisation ? period.StoreId != null :
                period.Role is not ("counter" or "inventory" or "manager") || !IsIdentifier(period.StoreId)))
            return false;

        return await WithOwnerLock(period.StaffId, async () =>
        {
            // Serializable indexed lookups protect the shared identifier space across both tables.
            if (await db.Set<StaffAssignment>().AnyAsync(x => x.AssignmentId == period.Id)
                || await db.Set<OrganisationGrant>().AnyAsync(x => x.GrantId == period.Id))
                return false;

            if (organisation)
            {
                if (await db.Set<OrganisationGrant>().AnyAsync(x => x.StaffId == period.StaffId &&
                    (period.Until == null || x.ActiveFrom < period.Until) &&
                    (x.ActiveUntil == null || period.From < x.ActiveUntil))) return false;
                db.Add(new OrganisationGrant
                {
                    GrantId = period.Id,
                    StaffId = period.StaffId,
                    ActiveFrom = period.From,
                    ActiveUntil = period.Until
                });
            }
            else
            {
                if (await db.Set<StaffAssignment>().AnyAsync(x => x.StaffId == period.StaffId &&
                    x.StoreId == period.StoreId && x.Role == period.Role &&
                    (period.Until == null || x.ActiveFrom < period.Until) &&
                    (x.ActiveUntil == null || period.From < x.ActiveUntil))) return false;
                db.Add(new StaffAssignment
                {
                    AssignmentId = period.Id,
                    StaffId = period.StaffId,
                    Role = period.Role,
                    StoreId = period.StoreId!,
                    ActiveFrom = period.From,
                    ActiveUntil = period.Until
                });
            }
            return true;
        });
    }

    public Task<bool> EndAsync(string staffId, string grantId, DateTime until) =>
        WithOwnerLock(staffId, async () =>
        {
            var store = await db.Set<StaffAssignment>().SingleOrDefaultAsync(x =>
                x.AssignmentId == grantId && x.StaffId == staffId);
            var org = await db.Set<OrganisationGrant>().SingleOrDefaultAsync(x =>
                x.GrantId == grantId && x.StaffId == staffId);
            if ((store == null) == (org == null) || !IsInstant(until)) return false;
            var start = store != null ? store.ActiveFrom : org!.ActiveFrom;
            var end = store != null ? store.ActiveUntil : org!.ActiveUntil;
            if (until <= start || until >= end) return false;
            if (store != null) store.ActiveUntil = until;
            else org!.ActiveUntil = until;
            return true;
        });

    private async Task<bool> WithOwnerLock(string staffId, Func<Task<bool>> change)
    {
        if (db.ChangeTracker.Entries().Any()) throw new InvalidOperationException("Use an isolated grant context.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var owners = await db.Set<Staff>().FromSql(
                $"SELECT * FROM staff WHERE staff_id = {staffId} FOR UPDATE").AsNoTracking().ToListAsync();
            if (owners.Count != 1 || !await change()) return false;
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return true;
        }
        finally { db.ChangeTracker.Clear(); }
    }
}
