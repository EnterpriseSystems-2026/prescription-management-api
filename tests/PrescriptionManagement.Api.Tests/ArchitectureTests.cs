namespace PrescriptionManagement.Api.Tests;

public sealed class ArchitectureTests
{
    [Fact]
    public void CoreAssembliesStayIndependentOfHttpAndDatabaseProviders()
    {
        var domain = typeof(Workspace).Assembly;
        var application = typeof(SessionManager).Assembly;
        Assert.NotEqual(domain, application);
        foreach (var assembly in new[] { domain, application })
        {
            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                var name = reference.Name!;
                if (assembly == application && name == domain.GetName().Name) continue;
                Assert.False(name.StartsWith("PrescriptionManagement.", StringComparison.Ordinal) ||
                    name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) ||
                    name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) ||
                    name.StartsWith("MySql", StringComparison.Ordinal), $"{assembly.GetName().Name} references {name}");
            }
        }
    }

    [Fact]
    public void GrantSelectionRequiresDistinctStoresAndOneRole()
    {
        Grant[] grants = [new("a", "manager", "A"), new("b", "manager", "B"),
            new("other", "manager", "A"), new("c", "counter", "B")];
        Assert.Equal(2, GrantPolicy.Resolve(grants, ["a", "b"])!.Length);
        Assert.Null(GrantPolicy.Resolve(grants, ["a", "other"]));
        Assert.Null(GrantPolicy.Resolve(grants, ["a", "c"]));
        Assert.Null(GrantPolicy.Resolve(grants, ["a", "a"]));
        Assert.Null(GrantPolicy.Resolve(grants, ["missing"]));
    }
}
