using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using PrescriptionManagement.Domain;
using PrescriptionManagement.Infrastructure.Persistence;

namespace PrescriptionManagement.Fixtures;

internal sealed partial class Profile
{
    private readonly JsonElement data;
    private readonly string[] lookup;
    private readonly string password;
    private readonly int shift;
    public string Name { get; }
    public DateTime Clock { get; }

    private Profile(string name, DateTime clock, JsonElement data, string[] lookup, string password)
    {
        Name = name;
        Clock = clock;
        this.data = data;
        this.lookup = lookup;
        this.password = password;
        var baseline = data.GetProperty("clockUtc").GetDateTime().Date.AddDays(name == "reporting" ? 2 : 0);
        shift = (clock.Date - baseline).Days;
    }

    public static Profile Load(string name, string utc, string folder, string password)
    {
        if (name is not ("counter" or "access" or "reporting" or "lookup") || password.Length < 16 ||
            !DateTime.TryParseExact(utc, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var clock) ||
            clock.Year is < 2000 or > 9998) throw new ArgumentException();

        static string Read(string path, string expected)
        {
            var content = File.ReadAllText(path).ReplaceLineEndings("\n");
            if (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))) != expected)
                throw new InvalidDataException();
            return content;
        }
        var data = JsonSerializer.Deserialize<JsonElement>(Read(Path.Combine(folder, "fictional-cases.json"),
            "44CF599E413FC8B8D28701796668913933B0ABF26E4C6C4D7BC7ADFFB6A89E27"));
        if (Value(data, "fixtureVersion") != "1.0") throw new InvalidDataException();
        var lookup = name == "lookup" ? Read(Path.Combine(folder, "lookup-1000.csv"),
            "F6B0DC6A7166A8FC2449CD17D814DC8AE643B536CAA084516DF03BD6E39BB56F")
            .TrimEnd().Split('\n')[1..] : [];
        return new(name, clock, data, lookup, password);
    }

    private static string Value(JsonElement row, string key) => row.GetProperty(key).GetString()!;
    private JsonElement.ArrayEnumerator Rows(string key) => data.GetProperty(key).EnumerateArray();

    public void Seed(PrescriptionContext db)
    {
        foreach (var row in Rows("stores"))
        {
            if (Name == "lookup" && Value(row, "storeId") != "A") continue;
            db.Add(new Store { StoreId = Value(row, "storeId"), StoreName = Value(row, "storeName"),
                TimeZone = Value(row, "timeZone") });
        }
        StaffAndGrants(db);
        if (Name == "lookup")
        {
            // The pinned v1 CSV contains no escaped or quoted fields.
            foreach (var line in lookup)
            {
                var fields = line.Split(',');
                db.Add(new Customer { CustomerId = fields[0], FullName = fields[1],
                    BirthDate = DateOnly.ParseExact(fields[2], "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Address = fields[3], Registration = bool.Parse(fields[4]) ? "active" : "inactive" });
            }
            return;
        }
        foreach (var row in Rows("customers"))
        {
            var id = Value(row, "customerId");
            if (Name == "access" && id != "C001") continue;
            var customer = new Customer { CustomerId = id, FullName = Value(row, "name"),
                Address = Value(row, "address"), BirthDate = DateOnly.ParseExact(Value(row, "birthDate"),
                    "yyyy-MM-dd", CultureInfo.InvariantCulture),
                Registration = row.GetProperty("active").GetBoolean() ? "active" : "inactive" };
            db.Add(customer);
            if (Name == "counter") Clinical(db, customer);
        }
        foreach (var row in Rows("medicines"))
        {
            if (Name == "access" && Value(row, "medicineId") != "M101") continue;
            db.Add(new Medicine { MedicineId = Value(row, "medicineId"), DisplayName = Value(row, "displayName"),
                DobCheck = row.GetProperty("dobCheck").GetBoolean() });
        }
        if (Name == "reporting")
        {
            Reporting(db);
            return;
        }
        foreach (var row in Rows("batches"))
        {
            if (Name == "access" && Value(row, "medicineId") != "M101") continue;
            db.Add(new StockBatch { BatchId = Value(row, "batchId"), MedicineId = Value(row, "medicineId"),
                StoreId = Value(row, "storeId"), LotCode = Value(row, "lotCode"),
                ExpiresOn = DateOnly.ParseExact(Value(row, "expiresOn"), "yyyy-MM-dd",
                    CultureInfo.InvariantCulture).AddDays(shift), OnHand = row.GetProperty("onHand").GetInt32() });
        }
    }

    private void StaffAndGrants(PrescriptionContext db)
    {
        var start = data.GetProperty("grantDefaults").GetProperty("activeFrom").GetDateTime().AddDays(shift);
        var hasher = new PasswordHasher<StaffAccount>();
        foreach (var row in Rows("staff"))
        {
            var id = Value(row, "staffId");
            if (Name == "lookup" && id != "S001" ||
                Name == "reporting" && id is not ("S001" or "S003" or "S004" or "S006" or "S009")) continue;
            db.Add(new Staff { StaffId = id, IdentityRef = id, DisplayName = Value(row, "displayName") });
            var account = new StaffAccount { IdentityRef = id, NormalizedUserName = id,
                Enabled = row.GetProperty("enabled").GetBoolean() && !(Name == "reporting" && id is "S001" or "S004"),
                SecurityStamp = Guid.NewGuid().ToString("N"), PasswordHash = "" };
            account.PasswordHash = hasher.HashPassword(account, password);
            db.Add(account);
            foreach (var grant in row.GetProperty("grants").EnumerateArray())
            {
                var key = Value(grant, "grantId");
                var role = Value(grant, "role");
                if (role == "administrator")
                    db.Add(new OrganisationGrant { GrantId = key, StaffId = id, ActiveFrom = start });
                else db.Add(new StaffAssignment { AssignmentId = key, StaffId = id, Role = role,
                    StoreId = Value(grant, "storeId"), ActiveFrom = start });
            }
        }
    }

    private void Clinical(PrescriptionContext db, Customer customer)
    {
        var id = customer.CustomerId;
        var clinical = data.GetProperty("clinical").GetProperty(id);
        DateTime? Review(string key) => clinical.GetProperty(key).GetProperty("reviewedAt").ValueKind ==
            JsonValueKind.Null ? null : Clock;
        customer.AllergyReviewedAt = Review("allergies");
        customer.ConditionReviewedAt = Review("conditions");
        customer.HistoryReviewedAt = Review("history");
        foreach (var entry in clinical.GetProperty("allergies").GetProperty("entries").EnumerateArray())
            db.Add(new Allergy { AllergyId = id, CustomerId = id, Substance = entry.GetString()! });
        foreach (var entry in clinical.GetProperty("conditions").GetProperty("entries").EnumerateArray())
            db.Add(new CustomerCondition { ConditionId = id, CustomerId = id, Description = entry.GetString()! });
        foreach (var entry in clinical.GetProperty("history").GetProperty("entries").EnumerateArray())
            db.Add(new PriorMedication { PriorId = Value(entry, "reference"), CustomerId = id,
                MedicineName = Value(entry, "medicineName"), SourceRef = Value(entry, "reference"),
                TakenOn = DateOnly.ParseExact(Value(entry, "takenOn"), "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(shift) });
    }
}
