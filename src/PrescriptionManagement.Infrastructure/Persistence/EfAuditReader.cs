using System.Data;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace PrescriptionManagement.Infrastructure.Persistence;

internal sealed class EfAuditReader(PrescriptionContext runtime, Func<string?> password) : IAuditReader
{
    public async Task<(int Total, AuditEvent[] Rows)> Read(AuditQuery query, CancellationToken token)
    {
        // Inherit the validated server, TLS settings and database. Never fall back to another login.
        var secret = password();
        if (string.IsNullOrWhiteSpace(secret)) throw new InvalidOperationException("Audit reader unavailable.");
        var connection = new MySqlConnectionStringBuilder(runtime.Database.GetDbConnection().ConnectionString);
        connection.UserID += "_audit";
        connection.Password = secret;
        await using var reader = new PrescriptionContext(new DbContextOptionsBuilder<PrescriptionContext>()
            .UseMySQL(connection.ConnectionString).Options);
        await using var snapshot = await reader.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var events = reader.Set<AuditEvent>().AsNoTracking()
            .Where(e => e.AtUtc >= query.Start && e.AtUtc < query.End);
        if (query.Action != null) events = events.Where(e => e.Action == query.Action);
        var total = query.After?.TotalRows ?? await events.CountAsync(token);
        if (query.After is { } cursor)
            events = events.Where(e => e.AtUtc < cursor.AtUtc ||
                (e.AtUtc == cursor.AtUtc && e.EventId.CompareTo(cursor.EventId) < 0));
        var rows = await events.OrderByDescending(e => e.AtUtc).ThenByDescending(e => e.EventId)
            .Take(query.PageSize)
            .Select(e => new AuditEvent
            {
                EventId = e.EventId, AtUtc = e.AtUtc, ActorStaffId = e.ActorStaffId,
                EffectiveRole = e.EffectiveRole, ScopeSnapshot = e.ScopeSnapshot,
                Action = e.Action, Outcome = e.Outcome, Reason = e.Reason, CorrelationId = e.CorrelationId
            }).ToArrayAsync(token);
        await snapshot.CommitAsync(token);
        return (total, rows);
    }
}
