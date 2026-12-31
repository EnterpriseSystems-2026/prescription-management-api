using System.Text.Json;

namespace PrescriptionManagement.Application.Sessions;

public sealed record AuditCursor(DateTime AtUtc, string EventId, int TotalRows);

public sealed record AuditQuery(DateTime Start, DateTime End, string? Action, int Page, int PageSize,
    AuditCursor? After = null)
{
    public bool Valid => Start.Kind == DateTimeKind.Utc && End.Kind == DateTimeKind.Utc &&
        Start.Year >= 1000 && Start < End && End - Start <= TimeSpan.FromDays(31) &&
        (Action == null || Identifier.IsValid(Action)) && Page >= 1 && PageSize is >= 1 and <= 100 &&
        (Page == 1) == (After == null);
}

public sealed record AuditEntry(string EventId, DateTime AtUtc, string? ActorStaffId, string? Role,
    string[] StoreIds, string Action, string Outcome, string Reason, string CorrelationId)
{
    public string? TargetRef => null;
}

public sealed record AuditPage(int Page, int PageSize, int TotalRows, AuditEntry[] Events);

public interface IAuditReader
{
    Task<(int Total, AuditEvent[] Rows)> Read(AuditQuery query, CancellationToken token);
}

public sealed class ReviewAudit(IAuditReader reader)
{
    public async Task<AuditPage> Execute(AuditQuery query, CancellationToken token)
    {
        if (!query.Valid) throw new ArgumentException("Invalid audit query.");
        var (total, rows) = await reader.Read(query, token);
        // The public ID is also the continuation key. Never page on a replacement value.
        if (rows.Any(e => !Identifier.IsValid(e.EventId)))
            throw new InvalidOperationException("Invalid audit event identifier.");
        return new(query.Page, query.PageSize, total, rows.Select(e => new AuditEntry(
            e.EventId, DateTime.SpecifyKind(e.AtUtc, DateTimeKind.Utc),
            Identifier.IsValid(e.ActorStaffId) ? e.ActorStaffId : null,
            e.EffectiveRole is "inventory" or "manager" or "counter" or "administrator" ? e.EffectiveRole : null,
            Stores(e), Code(e.Action), e.Outcome switch
            {
                "allowed" or "success" or "changed" or "cleared" or "revoked" => "allowed",
                "denied" => "denied",
                _ => "failed"
            }, Code(e.Reason), Code(e.CorrelationId))).ToArray());
    }

    private static string Code(string value) => Identifier.IsValid(value) ? value : "redacted";

    // Legacy string arrays can contain grant IDs. Stock and report reads use store arrays.
    private static string[] Stores(AuditEvent e)
    {
        if (e.ScopeSnapshot == null) return [];
        using var json = JsonDocument.Parse(e.ScopeSnapshot);
        var root = json.RootElement;
        if (root.ValueKind == JsonValueKind.Object &&
            (root.TryGetProperty("storeId", out var id) || root.TryGetProperty("StoreId", out id) ||
             root.TryGetProperty("store", out id)) &&
            id.ValueKind == JsonValueKind.String && Identifier.IsValid(id.GetString()))
            return [id.GetString()!];
        if (root.ValueKind != JsonValueKind.Array) return [];
        var stores = new List<string>();
        foreach (var item in root.EnumerateArray())
        {
            var value = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("StoreId", out var store)
                ? store : item.ValueKind == JsonValueKind.String && e.Action is "Availability" or "Inventory" or "PrescriptionReport"
                    ? item : default;
            if (value.ValueKind == JsonValueKind.String && Identifier.IsValid(value.GetString()))
                stores.Add(value.GetString()!);
        }
        return stores.Distinct().Take(100).ToArray();
    }
}
