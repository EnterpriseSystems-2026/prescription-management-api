namespace PrescriptionManagement.Domain.Access;

public sealed record Grant(string Id, string Role, string? StoreId);

public static class GrantPolicy
{
    public static Grant[]? Resolve(IReadOnlyCollection<Grant> grants, IReadOnlyCollection<string> ids)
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
}
