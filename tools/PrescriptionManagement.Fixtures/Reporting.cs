using PrescriptionManagement.Domain;
using PrescriptionManagement.Infrastructure.Persistence;

namespace PrescriptionManagement.Fixtures;

internal sealed partial class Profile
{
    private void Reporting(PrescriptionContext db)
    {
        foreach (var row in Rows("reportOnly"))
        {
            var id = Value(row, "reference");
            var store = Value(row, "storeId");
            var owner = db.Set<StaffAssignment>().Local.Single(a => a.StoreId == store && a.Role == "counter");
            var at = row.GetProperty("eventAt").GetDateTime().AddDays(shift);
            var medicine = db.Set<Medicine>().Local.Single(m => m.MedicineId == Value(row, "medicineId"));
            var units = row.GetProperty("units").GetInt32();
            var state = Value(row, "state");
            db.Add(new PrescriptionRequest { RequestId = id, OpenedBy = owner.AssignmentId, Revision = 2,
                CustomerId = Value(row, "customerId"), State = state, OpenedAt = at.AddMinutes(-1), UpdatedAt = at });
            db.Add(new RequestItem { ItemId = id, RequestId = id, MedicineId = medicine.MedicineId, Units = units,
                UsableAfter = state == "completed" ? 0 : null,
                MedicineNameSnapshot = state == "completed" ? medicine.DisplayName : null });
            void Evidence(string type, string outcome, int seconds) => db.Add(new Verification
            {
                EventId = id + type, RequestId = id, Revision = 2, CheckedBy = owner.AssignmentId,
                CheckType = type, Outcome = outcome, CheckedAt = at.AddSeconds(seconds)
            });
            Evidence("customerMatch", "pass", -30);
            if (medicine.DobCheck) Evidence("productDob", state == "completed" ? "pass" : "fail", -10);
            if (state != "completed") continue;

            // One dedicated, fully consumed lot per sale. No opening counter inventory.
            db.Add(new StockBatch { BatchId = id, StoreId = store, MedicineId = medicine.MedicineId,
                LotCode = id, OnHand = 0, ExpiresOn = DateOnly.FromDateTime(at).AddDays(30) });
            db.Add(new StockMovement { ItemId = id, BatchId = id, Units = units });
            db.Add(new Completion { RequestId = id, ConfirmedBy = owner.AssignmentId, ReceiptRef = id, CompletedAt = at });
            db.Add(new AuditEvent { EventId = "supply" + id, AtUtc = at, ActorStaffId = owner.StaffId,
                EffectiveRole = "counter", Action = "supply", Outcome = "success", Reason = "completed",
                TargetRef = id, CorrelationId = id, ScopeSnapshot = System.Text.Json.JsonSerializer.Serialize(new { store }) });
        }
    }

    public void Check(PrescriptionContext db)
    {
        if (Name != "reporting") return;
        var rows = (from c in db.Set<Completion>()
                    join r in db.Set<PrescriptionRequest>() on c.RequestId equals r.RequestId
                    join i in db.Set<RequestItem>() on c.RequestId equals i.RequestId
                    select new { c.ReceiptRef, c.CompletedAt, r.CustomerId, i.MedicineId, i.Units }).ToList();
        foreach (var check in Rows("reportChecks"))
        {
            var f = check.GetProperty("filter");
            var matches = rows.Where(x =>
                (!f.TryGetProperty("date", out var date) || x.CompletedAt.Date.AddDays(-shift) == date.GetDateTime()) &&
                (!f.TryGetProperty("customerId", out var customer) || x.CustomerId == customer.GetString()) &&
                (!f.TryGetProperty("medicineId", out var medicine) || x.MedicineId == medicine.GetString())).ToArray();
            if (matches.Sum(x => x.Units) != check.GetProperty("units").GetInt32() ||
                !matches.Select(x => x.ReceiptRef).Order().SequenceEqual(
                    check.GetProperty("refs").EnumerateArray().Select(x => x.GetString()).Order()))
                throw new InvalidDataException();
        }
    }

    public static void Verify(PrescriptionContext db, string name, DateTime clock)
    {
        var expected = name switch
        {
            "counter" => (2, 11, 4, 5, 8, 2, 0, 0, 0),
            "access" => (2, 11, 1, 1, 4, 0, 0, 0, 0),
            "reporting" => (2, 5, 4, 5, 3, 0, 4, 3, 3),
            "lookup" => (1, 1, 1000, 0, 0, 0, 0, 0, 0),
            _ => throw new InvalidDataException()
        };
        var actual = (db.Set<Store>().Count(), db.Set<StaffAccount>().Count(), db.Set<Customer>().Count(),
            db.Set<Medicine>().Count(), db.Set<StockBatch>().Count(), db.Set<PriorMedication>().Count(),
            db.Set<PrescriptionRequest>().Count(), db.Set<Completion>().Count(), db.Set<StockMovement>().Count());
        if (actual != expected || db.Set<StaffSession>().Any()) throw new InvalidDataException();
        if (name is "counter" or "access")
        {
            var day = DateOnly.FromDateTime(clock);
            var lots = db.Set<StockBatch>().Where(x => x.MedicineId == "M101").ToArray();
            int Usable(string store) => lots.Where(x => x.StoreId == store && x.ExpiresOn >= day).Sum(x => x.OnHand);
            if (Usable("A") != 10 || Usable("B") != 24 || lots.Where(x => x.StoreId == "A").Sum(x => x.OnHand) != 15 ||
                !db.Set<StaffAccount>().Any(x => x.IdentityRef == "S008" && !x.Enabled) ||
                db.Set<StaffAssignment>().Any(x => x.StaffId == "S010") ||
                db.Set<StaffAssignment>().Count(x => x.StaffId == "S006" && x.Role == "manager") != 2)
                throw new InvalidDataException();
        }
        if (name == "counter" && (!db.Set<Customer>().Any(x => x.CustomerId == "C001" &&
            x.AllergyReviewedAt == clock && x.HistoryReviewedAt == clock && x.ConditionReviewedAt == clock) ||
            db.Set<Allergy>().Count() != 1 || db.Set<CustomerCondition>().Count() != 1))
            throw new InvalidDataException();
        if (name == "reporting" && (db.Set<StockMovement>().Sum(x => x.Units) != 6 ||
            db.Set<StockBatch>().Any(x => x.OnHand != 0) || db.Set<Verification>().Count() != 6 ||
            db.Set<AuditEvent>().Count(x => x.Action == "supply") != 3 || db.Set<Completion>().Any(x => x.ReceiptRef == "P04")))
            throw new InvalidDataException();
        if (name == "lookup" && db.Set<Customer>().Any(c => !c.CustomerId.StartsWith("L")))
            throw new InvalidDataException();
    }
}
