using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PrescriptionManagement.Application.Stock;

namespace PrescriptionManagement.Infrastructure.Persistence;

// Database boundary only. Callers supply the authenticated session key and a fresh replacement digest.
// An isolated context prevents unrelated tracked changes being committed with a scope event.
public sealed class GrantSelectionStore(PrescriptionContext db, TimeProvider clock, ILogger<AuditWriter> log,
    GetStockAvailability stock, IAuditWriter audit) : IGrantSelection
{
    public Task<SelectionResult> RevalidateAsync(SelectionKey key, string reference) =>
        Apply(key, reference, null, null);

    public Task<SelectionResult> ReplaceAsync(SelectionKey key, string reference,
        IReadOnlyCollection<string> ids, byte[] replacement) =>
        Apply(key, reference, ids.ToArray(), replacement.ToArray());

    public async Task<SelectionResult> Apply(SelectionKey key, string reference,
        string[]? requested, byte[]? replacement, SessionAccess? access = null)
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

            var auditAction = access?.Work?.Operation == Operation.MedicationHistory
                ? "HistoryRead" : access?.Operation?.ToString();
            async Task<SelectionResult> Deny(SelectionResult result, string? actor, string? scope = null)
            {
                if (!await audit.Write(reference, auditAction ?? "workspace",
                    "denied", result.ToString(), actor, actor == null ? null : row?.SelectedRole, scope))
                    return SelectionResult.AuditUnavailable;
                await transaction.CommitAsync();
                return result;
            }

            if (row == null || row.RevokedAt != null || !row.TicketDigest.SequenceEqual(key.Digest))
                return await Deny(SelectionResult.Inactive, null);

            if (access != null)
            {
                var accounts = await db.Set<StaffAccount>().FromSql(
                    $"SELECT * FROM staff_accounts WHERE identity_ref = {owner[0].IdentityRef} FOR SHARE")
                    .AsNoTracking().ToListAsync();
                now = clock.GetUtcNow().UtcDateTime;
                if (now >= row.ExpiresAt || row.LastSeen.AddMinutes(access.IdleMinutes) <= now ||
                    accounts.SingleOrDefault() is not { Enabled: true } account || account.SecurityStamp != access.Stamp)
                {
                    row.RevokedAt = now;
                    (await db.Set<SessionEncounter>().FindAsync(row.SessionId))?.Clear();
                    await db.SaveChangesAsync();
                    await transaction.CommitAsync();
                    await audit.Write(reference, "session", "revoked", "invalidated", row.StaffId);
                    return SelectionResult.Inactive;
                }
            }
            else if (now >= row.ExpiresAt) return await Deny(SelectionResult.Inactive, null);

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

            var current = GrantPolicy.Resolve(grants, previous);
            if ((previous.Count > 0 || row.SelectedRole != "none") &&
                (current == null || current[0].Role != row.SelectedRole))
            {
                var oldRole = row.SelectedRole;
                (await db.Set<SessionEncounter>().FindAsync(row.SessionId))?.Clear();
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
            void SetView(Grant[] selected)
            {
                if (access == null) return;
                access.View = new
                {
                    row.StaffId,
                    owner[0].DisplayName,
                    row.ContextVersion,
                    grants = grants.Select(x => new { grantId = x.Id, x.Role, x.StoreId }),
                    active = selected.Select(x => x.Id),
                    expiresAt = DateTime.SpecifyKind(row.ExpiresAt, DateTimeKind.Utc)
                };
            }

            if (requested == null)
            {
                if (access == null) return current == null ? SelectionResult.Inactive : SelectionResult.Current;
                var action = "session";
                if (access.Operation is { } operation)
                {
                    if (current == null) return await Deny(SelectionResult.Invalid, row.StaffId);
                    var workspace = new Workspace(row.SessionId, row.StaffId, row.ContextVersion,
                        row.SelectedRole, current.Where(x => x.StoreId != null).Select(x => x.StoreId!).ToArray());
                    // Reject a forbidden role before looking up any target resource.
                    if (!workspace.Allows(operation))
                        return await Deny(SelectionResult.Invalid, row.StaffId, JsonSerializer.Serialize(current));
                    if (access.Work is { } work)
                    {
                        if (workspace.Role != "counter" || current.Length != 1 || workspace.Stores.Length != 1)
                            return await Deny(SelectionResult.Invalid, row.StaffId);
                        row.LastSeen = now;
                        var outcome = work.Attempt == null
                            ? await work.Run(workspace, current[0].Id)
                            : await RequestOperationStore.RunCounter(db, clock, work, workspace, current[0].Id);
                        if (work.Clearance)
                        {
                            // An unavailable audit sink must never resurrect the last customer.
                            await db.SaveChangesAsync();
                            await transaction.CommitAsync();
                        }
                        if (!await audit.Write(reference, auditAction!, outcome.Success ? "success" : "denied",
                            outcome.Reason, row.StaffId, row.SelectedRole, outcome.AuditScope ?? JsonSerializer.Serialize(previous)))
                            return SelectionResult.AuditUnavailable;
                        if (!work.Clearance)
                        {
                            try { await transaction.CommitAsync(); }
                            catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException)
                            {
                                log.LogError("Reconcile customer transaction {Reference}", reference);
                                return SelectionResult.Uncertain;
                            }
                        }
                        access.Response = outcome;
                        return SelectionResult.Current;
                    }
                    if (access.Report is { } report)
                    {
                        if (operation != Operation.PrescriptionReport)
                            return await Deny(SelectionResult.Invalid, row.StaffId);
                        var page = await report(workspace);
                        if (page == null) return await Deny(SelectionResult.Invalid, row.StaffId);
                        row.LastSeen = now;
                        var stores = page.Filters.StoreIds;
                        if (!await audit.Write(reference, "PrescriptionReport", "success", "read",
                            row.StaffId, row.SelectedRole, JsonSerializer.Serialize(stores)))
                            return SelectionResult.AuditUnavailable;
                        await transaction.CommitAsync();
                        access.Scope = new AuthorisedScope(workspace, stores);
                        access.ReportPage = page;
                        return SelectionResult.Current;
                    }
                    var scope = workspace.Scope(operation, await access.Resolve!());
                    if (scope == null) return await Deny(SelectionResult.Invalid, row.StaffId);
                    access.Scope = new AuthorisedScope(workspace, scope);
                    action = operation.ToString();
                    row.LastSeen = now;
                    if (access.Audit is { } review)
                    {
                        if (operation != Operation.Audit || row.GrantId == null || current.Single().Id != row.GrantId)
                            return await Deny(SelectionResult.Invalid, row.StaffId);
                        var page = await review();
                        if (!await audit.Write(reference, "auditReview", "success", "read", row.StaffId,
                            row.SelectedRole, JsonSerializer.Serialize(previous)))
                            return SelectionResult.AuditUnavailable;
                        await transaction.CommitAsync();
                        access.Page = page;
                        return SelectionResult.Current;
                    }
                    if (access.MedicineId is { } medicineId)
                    {
                        // Keep the session and grant locks until the result has been audited.
                        access.Stock = await stock.ExecuteAsync(scope.Single(), medicineId, now);
                        var error = access.Stock.Error;
                        if (!await audit.Write(reference, action, error == null ? "success" : "denied",
                            error ?? "stockRead", row.StaffId, row.SelectedRole, JsonSerializer.Serialize(scope)))
                            return SelectionResult.AuditUnavailable;
                        await transaction.CommitAsync();
                        return SelectionResult.Current;
                    }
                }
                else
                {
                    if (grants.Count > 100 || grants.DistinctBy(x => x.Id).Count() != grants.Count)
                        return await Deny(SelectionResult.Invalid, row.StaffId);
                    SetView(current ?? []);
                }
                if (!await audit.Write(reference, action, "success", "read", row.StaffId,
                    row.SelectedRole, JsonSerializer.Serialize(previous))) return SelectionResult.AuditUnavailable;
                await transaction.CommitAsync();
                return SelectionResult.Current;
            }

            var next = GrantPolicy.Resolve(grants, requested);
            if (next == null || replacement is not { Length: 32 } || replacement.SequenceEqual(row.TicketDigest))
                return await Deny(SelectionResult.Invalid, row.StaffId);

            // The MySQL FK on selected_role requires old links gone before the role changes.
            (await db.Set<SessionEncounter>().FindAsync(row.SessionId))?.Clear();
            db.RemoveRange(links);
            await db.SaveChangesAsync();
            row.SelectedRole = next[0].Role;
            row.GrantId = row.SelectedRole == "administrator" ? next[0].Id : null;
            row.ContextVersion++;
            row.TicketDigest = replacement;
            if (access != null) row.LastSeen = now;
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
            SetView(next);
            return SelectionResult.Changed;
        }
        finally { db.ChangeTracker.Clear(); }
    }
}
