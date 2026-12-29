using Microsoft.EntityFrameworkCore;

namespace PrescriptionManagement.Infrastructure.Persistence;

public sealed partial class PrescriptionContext
{
    private static void MapMedications(ModelBuilder model)
    {
        var prior = model.Entity<PriorMedication>();
        prior.ToTable("prior_medications", t =>
        {
            t.HasCheckConstraint("ck_prior_name", "CHAR_LENGTH(TRIM(medicine_name)) > 0");
            t.HasCheckConstraint("ck_prior_source", "CHAR_LENGTH(TRIM(source_ref)) > 0");
        });
        prior.HasKey(x => x.PriorId);
        prior.Property(x => x.MedicineName).HasMaxLength(150);
        prior.Property(x => x.SourceRef).HasMaxLength(150).UseCollation("utf8mb4_0900_bin");
        // As for BirthDate, the provider materialises a MySQL DATE as DateTime.
        prior.Property(x => x.TakenOn).HasColumnType("date")
            .HasConversion(new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateOnly, DateTime>(
                d => d.ToDateTime(TimeOnly.MinValue), d => DateOnly.FromDateTime(d)));
        prior.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId);
        prior.HasIndex(x => x.SourceRef).IsUnique();
        prior.HasIndex(x => new { x.CustomerId, x.TakenOn, x.PriorId });

        var medicine = model.Entity<Medicine>();
        medicine.ToTable("medicines", t =>
        {
            t.HasCheckConstraint("ck_medicine_name", "CHAR_LENGTH(TRIM(display_name)) > 0");
            t.HasCheckConstraint("ck_medicine_dob", "dob_check IN (0,1)");
        });
        medicine.HasKey(x => x.MedicineId);
        medicine.Property(x => x.DisplayName).HasMaxLength(150);

        var item = model.Entity<RequestItem>();
        item.ToTable("request_items", t =>
        {
            t.HasCheckConstraint("ck_item_units", "units > 0");
            // KAN-69 will enforce completion state and freeze both fields in the supply transaction.
            t.HasCheckConstraint("ck_item_snapshot",
                "(usable_after IS NULL AND medicine_name_snapshot IS NULL) OR " +
                "(usable_after IS NOT NULL AND usable_after >= 0 AND medicine_name_snapshot IS NOT NULL " +
                "AND CHAR_LENGTH(TRIM(medicine_name_snapshot)) > 0)");
        });
        item.HasKey(x => x.ItemId);
        item.Property(x => x.MedicineNameSnapshot).HasMaxLength(150);
        item.HasOne<PrescriptionRequest>().WithMany().HasForeignKey(x => x.RequestId);
        item.HasOne<Medicine>().WithMany().HasForeignKey(x => x.MedicineId);
        item.HasIndex(x => new { x.RequestId, x.MedicineId }).IsUnique();
        item.HasIndex(x => new { x.MedicineId, x.RequestId });

        var completion = model.Entity<Completion>();
        completion.ToTable("completions", t =>
            t.HasCheckConstraint("ck_completion_receipt", "CHAR_LENGTH(TRIM(receipt_ref)) > 0"));
        completion.HasKey(x => x.RequestId);
        completion.HasOne<PrescriptionRequest>().WithOne().HasForeignKey<Completion>(x => x.RequestId);
        completion.HasOne<StaffAssignment>().WithMany().HasForeignKey(x => x.ConfirmedBy);
        completion.HasIndex(x => x.ReceiptRef).IsUnique();
        completion.HasIndex(x => new { x.CompletedAt, x.RequestId });
        completion.Property(x => x.CompletedAt).HasConversion(
            instant => RequireUtc(instant), stored => DateTime.SpecifyKind(stored, DateTimeKind.Utc));
    }

    private static DateTime RequireUtc(DateTime instant) => instant.Kind == DateTimeKind.Utc
        ? instant : throw new ArgumentException("Completion time must be UTC.", nameof(instant));
}
