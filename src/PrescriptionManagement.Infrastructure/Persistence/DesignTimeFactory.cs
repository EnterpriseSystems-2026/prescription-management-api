using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace PrescriptionManagement.Infrastructure.Persistence;

// Offline scaffolding only. No host registration or automatic database update.
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<PrescriptionContext>
{
    public PrescriptionContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PrescriptionContext>()
            .UseMySQL("Server=127.0.0.1;Database=offline;User ID=designonly;SslMode=Required")
            .Options);
}
