using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PrescriptionManagement.Api.Authentication;

namespace PrescriptionManagement.Api.Persistence;

public enum SelectionResult { Current, Changed, Invalid, Stale, Inactive, Cleared, AuditUnavailable }

public sealed record SelectionKey(string StaffId, string SessionId, byte[] Digest, long Version);

// Database boundary only. Callers supply the authenticated session key and a fresh replacement digest.
// An isolated context prevents unrelated tracked changes being committed with a scope event.
public sealed class GrantSelectionStore(PrescriptionContext db, TimeProvider clock, ILogger<AuditWriter> log)
{
    private readonly AuditWriter audit = new(db, clock, log);
    private sealed record Grant(string Id, string Role, string? StoreId);

    public Task<SelectionResult> RevalidateAsync(SelectionKey key, string reference) =>
        Apply(key, reference, null, null);

    public Task<SelectionResult> ReplaceAsync(SelectionKey key, string reference,
        IReadOnlyCollection<string> ids, byte[] replacement) =>
        Apply(key, reference, ids.ToArray(), replacement.ToArray());

    private async Task<SelectionResult> Apply(SelectionKey key, string reference,
        string[]? requested, byte[]? replacement)
    {
        if (db.ChangeTracker.Entries().Any()) throw new InvalidOperationException("Use an isolated selection context.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        try
        {
            // SELECT-only access to staff is sufficient. Grant maintenance takes the exclusive counterpart.
            var owner = await db.Set<Staff>().FromSql(
                $"SELECT * FROM staff WHERE staff_id = {key.StaffId} FOR SHARE").AsNoTracking().ToListAsync();
            if (owner.Count != 1) return SelectionResult.Inactive;
            var rows = await db.Set<StaffSession>().FromSql(
                $"SELECT * FROM staff_sessions WHERE session_id = {key.SessionId} AND staff_id = {key.StaffId} FOR UPDATE")
                .ToListAsync();
            var row = rows.SingleOrDefault();
            var now = clock.GetUtcNow().UtcDateTime;

            async Task<SelectionResult> Deny(SelectionResult result, string? actor)
            {
                if (!await audit.Write(reference, "workspace", "denied", result.ToString(), actor))
                    return SelectionResult.AuditUnavailable;
                await transaction.CommitAsync();
                return result;
            }

            if (row == null || row.RevokedAt != null || now >= row.ExpiresAt || !row.TicketDigest.SequenceEqual(key.Digest))
                return await Deny(SelectionResult.Inactive, null);

            var links = await db.Set<SessionAssignment>().Where(x => x.SessionId == row.SessionId)
                .OrderBy(x => x.AssignmentId).ToListAsync();
            var previous = links.Select(x => x.AssignmentId).ToList();
            if (row.GrantId != null) previous.Add(row.GrantId);

            var grants = await db.Set<StaffAssignment>()
                .Where(x => x.StaffId == key.StaffId && x.ActiveFrom <= now && (x.ActiveUntil == null || now < x.ActiveUntil))
                .OrderBy(x => x.AssignmentId).Take(101)
                .Select(x => new Grant(x.AssignmentId, x.Role, x.StoreId)).ToListAsync();
            grants.AddRange(await db.Set<OrganisationGrant>()
                .Where(x => x.StaffId == key.StaffId && x.ActiveFrom <= now && (x.ActiveUntil == null || now < x.ActiveUntil))
                .OrderBy(x => x.GrantId).Take(101)
                .Select(x => new Grant(x.GrantId, "administrator", null)).ToListAsync());

            Grant[]? Resolve(IReadOnlyCollection<string> ids)
            {
                if (ids.Count is < 1 or > 100 || grants.Count > 100 ||
                    grants.DistinctBy(x => x.Id).Count() != grants.Count ||
                    ids.Distinct().Count() != ids.Count) return null;
                var found = grants.Where(x => ids.Contains(x.Id)).ToArray();
                if (found.Length != ids.Count || found.Any(x => x.Role != found[0].Role) ||
                    (found.Length > 1 && found[0].Role != "manager") ||
                    found.DistinctBy(x => x.StoreId).Count() != found.Length) return null;
                return found;
            }

            var current = Resolve(previous);
            if ((previous.Count > 0 || row.SelectedRole != "none") &&
                (current == null || current[0].Role != row.SelectedRole))
            {
                var oldRole = row.SelectedRole;
                db.RemoveRange(links);
                await db.SaveChangesAsync();
                row.SelectedRole = "none";
                row.GrantId = null;
                row.ContextVersion++;
                await db.SaveChangesAsync();
                // A missing audit sink must never restore a revoked selection.
                await transaction.CommitAsync();
                return await audit.Write(reference, "workspace", "cleared", "grantEnded", row.StaffId,
                    oldRole, JsonSerializer.Serialize(previous)) ? SelectionResult.Cleared : SelectionResult.AuditUnavailable;
            }
            if (row.ContextVersion != key.Version) return await Deny(SelectionResult.Stale, row.StaffId);
            if (requested == null) return current == null ? SelectionResult.Inactive : SelectionResult.Current;

            var next = Resolve(requested);
            if (next == null || replacement is not { Length: 32 } || replacement.SequenceEqual(row.TicketDigest))
                return await Deny(SelectionResult.Invalid, row.StaffId);

            // The MySQL FK on selected_role requires old links gone before the role changes.
            db.RemoveRange(links);
            await db.SaveChangesAsync();
            row.SelectedRole = next[0].Role;
            row.GrantId = row.SelectedRole == "administrator" ? next[0].Id : null;
            row.ContextVersion++;
            row.TicketDigest = replacement;
            await db.SaveChangesAsync();
            if (row.GrantId == null)
                foreach (var grant in next)
                    db.Add(new SessionAssignment
                    {
                        SessionId = row.SessionId,
                        StaffId = row.StaffId,
                        AssignmentId = grant.Id,
                        Role = grant.Role
                    });
            if (!await audit.Write(reference, "workspace", "changed", "selection", row.StaffId,
                row.SelectedRole, JsonSerializer.Serialize(next))) return SelectionResult.AuditUnavailable;
            await transaction.CommitAsync();
            return SelectionResult.Changed;
        }
        finally { db.ChangeTracker.Clear(); }
    }
}
