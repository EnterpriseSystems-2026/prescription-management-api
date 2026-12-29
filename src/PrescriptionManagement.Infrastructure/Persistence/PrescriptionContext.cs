using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace PrescriptionManagement.Infrastructure.Persistence;

public sealed partial class PrescriptionContext(DbContextOptions<PrescriptionContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder model)
    {
        var staff = model.Entity<Staff>();
        staff.ToTable("staff");
        staff.HasKey(x => x.StaffId);
        staff.Property(x => x.IdentityRef).HasMaxLength(255).UseCollation("utf8mb4_0900_bin");
        staff.HasIndex(x => x.IdentityRef).IsUnique();
        staff.Property(x => x.DisplayName).HasMaxLength(150);

        var account = model.Entity<StaffAccount>();
        account.ToTable("staff_accounts");
        account.HasKey(x => x.IdentityRef);
        account.Property(x => x.IdentityRef).HasMaxLength(255).UseCollation("utf8mb4_0900_bin");
        account.Property(x => x.NormalizedUserName).HasMaxLength(128).UseCollation("utf8mb4_0900_bin");
        account.HasIndex(x => x.NormalizedUserName).IsUnique();
        account.Property(x => x.PasswordHash).HasMaxLength(512);

        var store = model.Entity<Store>();
        store.ToTable("stores");
        store.HasKey(x => x.StoreId);
        store.Property(x => x.StoreName).HasMaxLength(150);

        const string range = "active_until IS NULL OR active_until > active_from";
        var assignment = model.Entity<StaffAssignment>();
        assignment.ToTable("staff_assignments", t =>
        {
            t.HasCheckConstraint("ck_assignment_dates", range);
            t.HasCheckConstraint("ck_assignment_role", "role IN ('counter','inventory','manager')");
        });
        assignment.HasKey(x => x.AssignmentId);
        assignment.HasOne<Staff>().WithMany().HasForeignKey(x => x.StaffId);
        assignment.HasOne<Store>().WithMany().HasForeignKey(x => x.StoreId);
        assignment.HasIndex(x => new { x.StaffId, x.Role, x.StoreId, x.ActiveFrom }).IsUnique();
        assignment.HasAlternateKey(x => new { x.AssignmentId, x.StaffId, x.Role });

        // An organisation grant represents only the administrator role.
        var grant = model.Entity<OrganisationGrant>();
        grant.ToTable("organisation_grants", t => t.HasCheckConstraint("ck_grant_dates", range));
        grant.HasKey(x => x.GrantId);
        grant.HasOne<Staff>().WithMany().HasForeignKey(x => x.StaffId);
        grant.HasAlternateKey(x => new { x.GrantId, x.StaffId });
        grant.HasIndex(x => new { x.StaffId, x.ActiveFrom }).IsUnique();

        var session = model.Entity<StaffSession>();
        session.ToTable("staff_sessions", t =>
        {
            t.HasCheckConstraint("ck_session_version", "context_version >= 1");
            t.HasCheckConstraint("ck_session_time", "last_seen < expires_at");
            t.HasCheckConstraint("ck_session_scope",
                "(grant_id IS NULL AND selected_role IN ('none','counter','inventory','manager')) OR " +
                "(grant_id IS NOT NULL AND selected_role = 'administrator')");
        });
        session.HasKey(x => x.SessionId);
        session.HasOne<Staff>().WithMany().HasForeignKey(x => x.StaffId);
        session.HasOne<OrganisationGrant>().WithMany()
            .HasForeignKey(x => new { x.GrantId, x.StaffId })
            .HasPrincipalKey(x => new { x.GrantId, x.StaffId });
        session.Property(x => x.TicketDigest).HasColumnType("varbinary(32)");
        session.ToTable(t => t.HasCheckConstraint("ck_ticket_length", "OCTET_LENGTH(ticket_digest) = 32"));
        session.HasIndex(x => x.TicketDigest).IsUnique();
        session.HasIndex(x => new { x.StaffId, x.RevokedAt });
        session.HasIndex(x => x.ExpiresAt);
        session.Property(x => x.ContextVersion).IsConcurrencyToken();
        session.Property(x => x.RevokedAt).IsConcurrencyToken();
        session.Property(x => x.LastSeen).IsConcurrencyToken();

        var link = model.Entity<SessionAssignment>();
        link.ToTable("session_assignments");
        link.HasKey(x => new { x.SessionId, x.AssignmentId });
        link.HasOne<StaffSession>().WithMany().HasForeignKey(x => new { x.SessionId, x.StaffId })
            .HasPrincipalKey(x => new { x.SessionId, x.StaffId }).OnDelete(DeleteBehavior.Cascade);
        link.HasOne<StaffAssignment>().WithMany()
            .HasForeignKey(x => new { x.AssignmentId, x.StaffId, x.Role })
            .HasPrincipalKey(x => new { x.AssignmentId, x.StaffId, x.Role });
        // Keep SelectedRole mutable. The migration adds a matching FK to this unique index.
        session.HasIndex(x => new { x.SessionId, x.StaffId, x.SelectedRole }).IsUnique();

        var audit = model.Entity<AuditEvent>();
        audit.ToTable("audit_events");
        audit.HasKey(x => x.EventId);
        audit.HasOne<Staff>().WithMany().HasForeignKey(x => x.ActorStaffId);
        audit.Property(x => x.ScopeSnapshot).HasColumnType("json");
        audit.HasIndex(x => new { x.AtUtc, x.EventId });
        audit.HasIndex(x => new { x.Action, x.AtUtc, x.EventId });
        audit.HasIndex(x => x.CorrelationId);

        MapCustomers(model);
        MapMedications(model);
        MapStockBatches(model);
        foreach (var entity in model.Model.GetEntityTypes())
        {
            var table = entity.GetTableName();
            foreach (var p in entity.GetProperties())
            {
                p.SetColumnName(Snake(p.Name));
                if (p.ClrType == typeof(string) && p.GetMaxLength() == null && p.Name != "ScopeSnapshot")
                {
                    p.SetMaxLength(64);
                    p.SetCollation("utf8mb4_0900_bin");
                }
                if ((Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(DateTime))
                    p.SetColumnType("datetime(6)");
            }
            foreach (var key in entity.GetKeys())
                key.SetName((key.IsPrimaryKey() ? "pk_" : "uq_owner_") + table);
            foreach (var index in entity.GetIndexes())
                if (index.FindAnnotation(RelationalAnnotationNames.Name) == null)
                    index.SetDatabaseName((index.IsUnique ? "uq_" : "ix_") + table + "_" +
                        string.Join("_", index.Properties.Select(p => Snake(p.Name))));
            foreach (var fk in entity.GetForeignKeys())
            {
                if (fk.PrincipalEntityType.ClrType != typeof(StaffSession))
                    fk.DeleteBehavior = DeleteBehavior.Restrict;
                fk.SetConstraintName($"fk_{table}_{fk.PrincipalEntityType.GetTableName()}");
            }
        }
    }

    private static string Snake(string name) => JsonNamingPolicy.SnakeCaseLower.ConvertName(name);
}
