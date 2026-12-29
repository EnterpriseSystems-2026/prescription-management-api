using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using PrescriptionManagement.Api.Persistence;
using static PrescriptionManagement.Api.Tests.SessionPersistenceTests;

namespace PrescriptionManagement.Api.Tests;

public sealed class MedicationPersistenceTests
{
    private static readonly DateTime At = new DateTime(2027, 7, 10, 23, 30, 0, DateTimeKind.Utc).AddMicroseconds(123456);

    [Fact]
    public void CompletionMappingRequiresUtc()
    {
        using var db = new DesignTimeFactory().CreateDbContext([]);
        var converter = db.Model.FindEntityType(typeof(Completion))!
            .FindProperty(nameof(Completion.CompletedAt))!.GetValueConverter()!;
        Assert.Throws<ArgumentException>(() => converter.ConvertToProvider(DateTime.SpecifyKind(At, DateTimeKind.Unspecified)));
        Assert.Equal(At, converter.ConvertToProvider(At));
    }

    private static PriorMedication Prior(string id, string source, DateOnly? date = null) => new()
    {
        PriorId = id,
        CustomerId = "C001",
        MedicineName = id == "H01" ? "Sample item M103" : "Sample item M102",
        SourceRef = source,
        TakenOn = date
    };

    private static RequestItem Line(string id, string request, int units = 1, int? balance = null, string? snapshot = null) =>
        new()
        {
            ItemId = id,
            RequestId = request,
            MedicineId = "M101",
            Units = units,
            UsableAfter = balance,
            MedicineNameSnapshot = snapshot
        };

    private static Completion Receipt(string request, string receipt, string assignment = "K51counter") => new()
    {
        RequestId = request,
        ReceiptRef = receipt,
        ConfirmedBy = assignment,
        CompletedAt = At
    };

    // Deliberately partial synthetic supplies. There are no KAN-69 movements in this schema.
    private static void Seed(PrescriptionContext db)
    {
        db.AddRange(
            Prior("H01", "import/1", new(2026, 10, 21)),
            Prior("H02", "import/2", new(2026, 12, 4)),
            new Medicine { MedicineId = "M101", DisplayName = "Original M101", DobCheck = true },
            new Medicine { MedicineId = "M102", DisplayName = "Sample item M102", DobCheck = false });

        void Fixture(string key, string state, string owner = "K51counter", string customer = "C001")
        {
            db.Add(new PrescriptionRequest
            {
                RequestId = key,
                OpenedBy = owner,
                CustomerId = customer,
                State = state,
                Revision = 2,
                OpenedAt = At.AddMinutes(-5),
                UpdatedAt = At
            });
            if (state == "completed")
            {
                db.Add(Receipt(key, "P" + key, owner));
                db.Add(Line("I" + key, key, balance: 0, snapshot: "Original M101"));
            }
            else db.Add(Line("I" + key, key));
        }

        Fixture("R61A", "completed");
        Fixture("R61B", "completed", "K51B");
        Fixture("R61C", "completed", customer: "C002");
        Fixture("R61D", "draft");
        Fixture("R61E", "refused");
        Fixture("R61F", "cancelled");
        db.SaveChanges();
    }

    private static void Reject(object row, int number)
    {
        using var db = Open("m");
        db.Add(row);
        var error = Assert.Throws<DbUpdateException>(() => db.SaveChanges());
        Assert.Equal(number, Assert.IsType<MySqlException>(error.InnerException).Number);
    }

    [DisposableMySqlFact]
    public void MedicationPersistenceRoundTrip()
    {
        using var writer = Open("m");
        Seed(writer);
        using var reader = Open("r");
        var priors = reader.Set<PriorMedication>().Where(x => x.CustomerId == "C001")
            .OrderByDescending(x => x.TakenOn).ToArray();
        Assert.Equal(new[] { "H02", "H01" }, priors.Select(x => x.PriorId));
        Assert.Equal(new DateOnly(2026, 12, 4), priors[0].TakenOn);
        Assert.Empty(reader.Set<PriorMedication>().Where(x => x.CustomerId == "C002"));
        Assert.False(reader.Set<Medicine>().Any(x => x.MedicineId == "m101"));
        Assert.True(reader.Set<Medicine>().Single(x => x.MedicineId == "M101").DobCheck);

        writer.Set<Medicine>().Single(x => x.MedicineId == "M101").DisplayName = "Renamed M101";
        writer.SaveChanges();
        Assert.Equal("Renamed M101", reader.Set<Medicine>().AsNoTracking().Single(x => x.MedicineId == "M101").DisplayName);

        // Fixture reconciliation only. No history endpoint or confirmation workflow.
        var rows = (from request in reader.Set<PrescriptionRequest>()
                    join receipt in reader.Set<Completion>() on request.RequestId equals receipt.RequestId
                    join line in reader.Set<RequestItem>() on request.RequestId equals line.RequestId
                    join opener in reader.Set<StaffAssignment>() on request.OpenedBy equals opener.AssignmentId
                    join signer in reader.Set<StaffAssignment>() on receipt.ConfirmedBy equals signer.AssignmentId
                    where request.CustomerId == "C001" && request.State == "completed"
                    orderby line.ItemId
                    select new
                    {
                        line.ItemId,
                        line.MedicineNameSnapshot,
                        line.UsableAfter,
                        receipt.CompletedAt,
                        opener.StoreId,
                        SignerStore = signer.StoreId
                    }).ToArray();
        Assert.Equal(new[] { "IR61A", "IR61B" }, rows.Select(x => x.ItemId));
        Assert.Equal(new[] { "A", "B" }, rows.Select(x => x.StoreId));
        Assert.All(rows, row =>
        {
            Assert.Equal(row.StoreId, row.SignerStore);
            Assert.Equal(At, row.CompletedAt);
            Assert.Equal(DateTimeKind.Utc, row.CompletedAt.Kind);
            Assert.Equal("Original M101", row.MedicineNameSnapshot);
            Assert.Equal(0, row.UsableAfter);
        });
        Assert.Equal(3, reader.Set<RequestItem>().Count(x => x.MedicineNameSnapshot == null && x.UsableAfter == null));
        Assert.Equal(3, reader.Set<Completion>().Count());

        Reject(Prior("H03", "import/1"), 1062);
        Reject(Receipt("R61A", "other"), 1062);
        Reject(Receipt("R61D", "PR61A"), 1062);
        Reject(Line("duplicate", "R61A"), 1062);
        Reject(Line("orphan", "missing"), 1452);
        Reject(Receipt("R61D", "unused", "missing"), 1452);
        var external = Prior("H03", "import/3");
        external.CustomerId = "missing";
        Reject(external, 1452);

        foreach (var item in new[] { Line("zero", "R61D", 0), Line("negative", "R61D", -1),
            Line("partial", "R61D", balance: 1), Line("missing", "R61D", snapshot: "Name"),
            Line("blank", "R61D", balance: 1, snapshot: " "), Line("bad", "R61D", balance: -1, snapshot: "Name") })
        {
            item.MedicineId = "M102";
            Reject(item, 3819);
        }

        using var tx = writer.Database.BeginTransaction();
        writer.Add(Prior("H03", "import/3"));
        writer.SaveChanges();
        writer.ChangeTracker.Clear();
        Assert.Null(writer.Set<PriorMedication>().Single(x => x.PriorId == "H03").TakenOn);
        tx.Rollback();
        Assert.Equal(2, reader.Set<PriorMedication>().Count());
    }
}
