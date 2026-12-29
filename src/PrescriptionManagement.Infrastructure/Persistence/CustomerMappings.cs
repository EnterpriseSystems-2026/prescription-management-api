using Microsoft.EntityFrameworkCore;

namespace PrescriptionManagement.Infrastructure.Persistence;

public sealed partial class PrescriptionContext
{
    private static void MapCustomers(ModelBuilder model)
    {
        var customer = model.Entity<Customer>();
        customer.ToTable("customers", t =>
        {
            t.HasCheckConstraint("ck_customer_registration", "registration IN ('active','inactive')");
            t.HasCheckConstraint("ck_customer_version", "identity_version > 0");
            t.HasCheckConstraint("ck_customer_name", "CHAR_LENGTH(TRIM(full_name)) > 0");
        });
        customer.HasKey(x => x.CustomerId);
        customer.Property(x => x.FullName).HasMaxLength(150);
        customer.Property(x => x.Address).HasMaxLength(300);
        // The MySQL reader materialises DATE as DateTime. Keep the public value calendar-only.
        customer.Property(x => x.BirthDate).HasColumnType("date")
            .HasConversion(d => d.ToDateTime(TimeOnly.MinValue), d => DateOnly.FromDateTime(d));
        customer.Property(x => x.IdentityVersion).HasDefaultValue(1L).IsConcurrencyToken();

        var allergy = model.Entity<Allergy>();
        allergy.ToTable("allergies");
        allergy.HasKey(x => x.AllergyId);
        allergy.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId);
        allergy.Property(x => x.Substance).HasMaxLength(160);

        var condition = model.Entity<CustomerCondition>();
        condition.ToTable("customer_conditions");
        condition.HasKey(x => x.ConditionId);
        condition.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId);
        condition.Property(x => x.Description).HasMaxLength(300);

        var request = model.Entity<PrescriptionRequest>();
        request.ToTable("prescription_requests", t =>
        {
            t.HasCheckConstraint("ck_request_revision", "revision > 0");
            t.HasCheckConstraint("ck_request_operation",
                "(operation_generation = 0 AND operation_id IS NULL AND operation_status IS NULL) OR " +
                "(operation_generation > 0 AND operation_id IS NOT NULL AND CHAR_LENGTH(operation_id) = 32 " +
                "AND operation_status IS NOT NULL AND ((MOD(operation_generation,2) = 1 AND operation_status = 'pending') OR (MOD(operation_generation,2) = 0 AND operation_status IN ('committed','aborted'))))");
            t.HasCheckConstraint("ck_request_dates", "updated_at >= opened_at");
            t.HasCheckConstraint("ck_request_state",
                "state IN ('draft','pendingId','ready','refused','cancelled','completed')");
        });
        request.HasKey(x => x.RequestId);
        request.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId);
        request.HasOne<StaffAssignment>().WithMany().HasForeignKey(x => x.OpenedBy);
        request.Property(x => x.Revision).IsConcurrencyToken();
        // The slot is private to storage. Ordinary draft inserts omit all three columns.
        request.Property<long>("OperationGeneration").HasDefaultValue(0L).IsConcurrencyToken();
        request.Property<string>("OperationId").HasMaxLength(32).UseCollation("utf8mb4_0900_bin")
            .ValueGeneratedOnAdd();
        request.Property<string>("OperationStatus").HasMaxLength(9).UseCollation("utf8mb4_0900_bin")
            .ValueGeneratedOnAdd().IsConcurrencyToken();
        request.HasIndex("OperationId").IsUnique();
        request.HasIndex(x => new { x.CustomerId, x.State, x.RequestId });
        request.HasIndex(x => new { x.OpenedBy, x.State });

        var evidence = model.Entity<Verification>();
        evidence.ToTable("verifications", t =>
        {
            t.HasCheckConstraint("ck_verification_revision", "revision > 0");
            t.HasCheckConstraint("ck_verification_type", "check_type IN ('customerMatch','productDob')");
            t.HasCheckConstraint("ck_verification_outcome", "outcome IN ('pass','fail','unavailable')");
        });
        evidence.HasKey(x => x.EventId);
        evidence.HasOne<PrescriptionRequest>().WithMany().HasForeignKey(x => x.RequestId);
        evidence.HasOne<StaffAssignment>().WithMany().HasForeignKey(x => x.CheckedBy);
        evidence.HasIndex(x => new { x.RequestId, x.Revision, x.CheckType, x.CheckedAt, x.EventId })
            .HasDatabaseName("ix_verifications_request_evidence");

        var slot = model.Entity<SessionEncounter>();
        slot.ToTable("session_encounters", t =>
        {
            t.HasCheckConstraint("ck_encounter_versions", "lookup_generation > 0 AND context_version > 0");
            t.HasCheckConstraint("ck_encounter_binding",
                "(request_id IS NULL AND verification_id IS NULL AND assignment_id IS NULL " +
                "AND request_revision IS NULL AND identity_version IS NULL) OR " +
                "(request_id IS NOT NULL AND verification_id IS NOT NULL AND assignment_id IS NOT NULL " +
                "AND request_revision IS NOT NULL AND request_revision > 0 " +
                "AND identity_version IS NOT NULL AND identity_version > 0)");
        });
        slot.HasKey(x => x.SessionId);
        slot.HasOne<StaffSession>().WithOne().HasForeignKey<SessionEncounter>(x => x.SessionId)
            .OnDelete(DeleteBehavior.Cascade);
        slot.HasOne<StaffAssignment>().WithMany().HasForeignKey(x => x.AssignmentId);
        slot.HasOne<PrescriptionRequest>().WithMany().HasForeignKey(x => x.RequestId);
        // Reject a binding assembled from different requests, revisions or checking assignments.
        slot.HasOne<Verification>().WithMany()
            .HasForeignKey(x => new { x.VerificationId, x.RequestId, x.RequestRevision, x.AssignmentId })
            .HasPrincipalKey(x => new { x.EventId, x.RequestId, x.Revision, x.CheckedBy });
        slot.HasIndex(x => new { x.VerificationId, x.RequestId, x.RequestRevision, x.AssignmentId })
            .HasDatabaseName("ix_session_encounters_evidence");
        slot.Property(x => x.LookupGeneration).IsConcurrencyToken();
        slot.Property(x => x.ContextVersion).IsConcurrencyToken();
    }

    // All permitted identity edits use tracked entities. Runtime has SELECT only on customers.
    private void StampCustomerChanges()
    {
        foreach (var entry in ChangeTracker.Entries<Customer>().Where(e => e.State == EntityState.Modified))
        {
            var version = entry.Property(x => x.IdentityVersion);
            var changed = entry.Property(x => x.FullName).IsModified ||
                entry.Property(x => x.BirthDate).IsModified || entry.Property(x => x.Registration).IsModified;
            version.CurrentValue = changed ? checked(version.OriginalValue + 1) : version.OriginalValue;
        }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampCustomerChanges();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampCustomerChanges();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }
}
