using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using PrescriptionManagement.Application.Stock;

namespace PrescriptionManagement.Infrastructure.Persistence;

public static class Registration
{
    public static void AddPrescriptionStorage(this IServiceCollection services, Func<IServiceProvider, string?> connection,
        Func<IServiceProvider, string?> auditPassword)
    {
        services.AddScoped<ICustomerStore, CustomerStore>();
        services.AddScoped<ISupplyStore, SupplyStore>();
        services.AddScoped<ISessionStore, SessionStore>();
        services.AddScoped<IGrantSelection, GrantSelectionStore>();
        services.AddScoped<IReportReader, EfReportReader>();
        services.AddScoped<IStockReader, EfStockReader>();
        services.AddScoped<IAuditReader>(sp => new EfAuditReader(sp.GetRequiredService<PrescriptionContext>(),
            () => auditPassword(sp)));
        services.AddScoped<IAuditWriter, AuditWriter>();
        services.AddDbContext<PrescriptionContext>((sp, options) =>
        {
            var raw = connection(sp);
            if (string.IsNullOrWhiteSpace(raw)) return;
            var db = new MySqlConnectionStringBuilder(raw);
            if (db.SslMode is not (MySqlSslMode.VerifyCA or MySqlSslMode.VerifyFull)
                || db.UserID is "root" or "pms_migrate" || string.IsNullOrEmpty(db.Password))
                throw new InvalidOperationException("Use a restricted TLS runtime connection.");
            options.UseMySQL(raw);
        });
    }
}
