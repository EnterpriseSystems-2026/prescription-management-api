using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using static PrescriptionManagement.Api.Tests.SessionPersistenceTests;

namespace PrescriptionManagement.Api.Tests;

public sealed partial class VerificationApiTests
{
    [DisposableMySqlFact]
    public Task ConfirmationHttpRoundTrip() => RunHttpRoundTrip(true);

    private static async Task CheckConfirmation(PrescriptionContext db, HttpClient counter,
        Func<HttpClient, Task<string>> open, Func<string, string, Task<HttpClient>> login, Probe probe, Clock clock)
    {
        const string root = "/api/v1/prescriptions/";
        const string session = "/api/v1/session";
        var revision = new { expectedRevision = 2 };
        var pass = new { expectedRevision = 2, type = "productDob", outcome = "pass" };
        async Task<string> Select(HttpClient client, string medicine = "M101")
        {
            var url = root + await open(client);
            (await client.SendOperation(HttpMethod.Patch, url,
                new { expectedRevision = 1, medicineId = medicine, units = 1 })).EnsureSuccessStatusCode();
            return url;
        }
        async Task<string> Ready()
        {
            var url = await Select(counter);
            (await counter.PostOperation(url + "/verifications", pass)).EnsureSuccessStatusCode();
            return url;
        }
        static async Task Error(HttpResponseMessage response, int status, string code)
        {
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal((status, code), ((int)response.StatusCode, problem.GetProperty("code").GetString()));
            Assert.True(response.Headers.CacheControl?.NoStore);
        }

        // KAN-69 left four usable units at A. Add six with a later expiry.
        var day = new DateOnly(2027, 1, 15);
        db.AddRange(new StockBatch { BatchId = "A67", StoreId = "A", MedicineId = "M101",
            LotCode = "A67", ExpiresOn = day.AddMonths(4), OnHand = 6 },
            new StockBatch { BatchId = "last67", StoreId = "A", MedicineId = "M103",
                LotCode = "L67", ExpiresOn = day, OnHand = 1 });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        int Usable(string store) => db.Set<StockBatch>().Where(x => x.StoreId == store &&
            x.MedicineId == "M101" && x.ExpiresOn >= day).Sum(x => x.OnHand);
        var initial = db.Set<Completion>().Count();
        var movements = db.Set<StockMovement>().Count();
        Assert.Equal((10, 24), (Usable("A"), Usable("B")));

        // US06: reconcile fresh batch reads independently of the API's stock policy.
        static void Warning(JsonElement value, string? expected)
        {
            Assert.Equal(expected != null, value.GetProperty("lowStock").GetBoolean());
            Assert.Equal(expected, value.GetProperty("warningText").GetString());
        }

        async Task Availability(string store, string medicine, int physical, int usable, string? warning)
        {
            var lots = await db.Set<StockBatch>().AsNoTracking()
                .Where(x => x.StoreId == store && x.MedicineId == medicine).ToArrayAsync();
            Assert.Equal(physical, lots.Sum(x => x.OnHand));
            Assert.Equal(usable, lots.Where(x => x.ExpiresOn >= day).Sum(x => x.OnHand));
            var live = await counter.GetFromJsonAsync<JsonElement>(
                $"/api/v1/stores/{store}/availability?medicineId={medicine}");
            Assert.Equal(store, live.GetProperty("storeId").GetString());
            Assert.Equal(medicine, live.GetProperty("medicineId").GetString());
            Assert.Equal(usable, live.GetProperty("usableUnits").GetInt32());
            Warning(live, warning);
        }

        await Availability("A", "M101", 15, 10, null);
        var draft = root + await open(counter);
        foreach (var units in new[] { 0, -1, 1.5, 11 })
        {
            var edit = await counter.SendOperation(HttpMethod.Patch, draft,
                new { expectedRevision = 1, medicineId = "M101", units });
            if (units == 1.5) await Error(edit, 400, "invalidRequest");
            else if (units > 10) await Error(edit, 409, "insufficientStock");
            else await Error(edit, 422, "invalidQuantity");
        }
        await Error(await counter.SendOperation(HttpMethod.Patch, draft,
            new { expectedRevision = 1, medicineId = "M999", units = 1 }), 404, "notFound");
        foreach (var outcome in new[] { "fail", "unavailable" })
        {
            var url = await Select(counter);
            await Error(await counter.PostOperation(url + "/confirm", revision), 409, "notReady");
            (await counter.PostOperation(url + "/verifications",
                new { expectedRevision = 2, type = "productDob", outcome })).EnsureSuccessStatusCode();
            await Error(await counter.PostOperation(url + "/confirm", revision), 409, "staleRevision");
        }

        var edited = await Ready();
        (await counter.SendOperation(HttpMethod.Patch, edited,
            new { expectedRevision = 2, medicineId = "M101", units = 2 })).EnsureSuccessStatusCode();
        await Error(await counter.PostOperation(edited + "/confirm", revision), 409, "staleRevision");
        await Error(await counter.PostOperation(edited + "/confirm", new { expectedRevision = 3 }), 409, "notReady");
        var cleared = await Ready();
        await Error(await counter.PostAsJsonAsync(root.TrimEnd('/'),
            new { customerId = "C001", name = "wrong", birthDate = "2000-01-15" }), 403, "matchFailed");
        await Error(await counter.PostOperation(cleared + "/confirm", revision), 403, "accessDenied");
        var inactive = await Ready();
        var person = db.Set<Customer>().Single(x => x.CustomerId == "C001");
        person.Registration = "inactive";
        await db.SaveChangesAsync();
        await Error(await counter.PostOperation(inactive + "/confirm", revision), 403, "accessDenied");
        person.Registration = "active";
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var resource = await Ready();
        var request = resource[root.Length..];
        var confirm = resource + "/confirm";
        await Error(await counter.PostOperation(confirm, new { expectedRevision = 2, units = 0 }), 400, "invalidRequest");
        await Error(await counter.PostOperation(confirm, new { expectedRevision = 0 }), 422, "invalidInput");
        var version = await counter.VersionFor(resource);
        // AC5: abort inside the database immediately after updating the locked batch.
        var failedWrite = Guid.NewGuid();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER fail_deduction_67 AFTER UPDATE ON stock_batches
            FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Synthetic interruption'
            """);
        try
        {
            await Error(await counter.PostOperation(confirm, revision, failedWrite, version), 503, "unavailable");
        }
        finally { await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_deduction_67"); }
        Assert.Equal((initial, movements, 10, 24), (db.Set<Completion>().Count(),
            db.Set<StockMovement>().Count(), Usable("A"), Usable("B")));
        Assert.Equal("ready", db.Set<PrescriptionRequest>().AsNoTracking().Single(x => x.RequestId == request).State);
        (await counter.PostOperation(resource + "/reconcile",
            new { expectedRevision = 2, action = "fence" }, failedWrite, version)).EnsureSuccessStatusCode();
        version = await counter.VersionFor(resource);
        var interrupted = Guid.NewGuid();
        probe.Fail = "supplyConfirmed"; // after the stock and completion writes, before outer commit
        await Error(await counter.PostOperation(confirm, revision, interrupted, version), 503, "auditUnavailable");
        probe.Fail = null;
        await Error(await counter.GetAsync(resource), 409, "savePending");
        (await counter.PostOperation(resource + "/reconcile",
            new { expectedRevision = 2, action = "fence" }, interrupted, version)).EnsureSuccessStatusCode();
        Assert.Equal((initial, movements, 10, 24), (db.Set<Completion>().Count(),
            db.Set<StockMovement>().Count(), Usable("A"), Usable("B")));
        Assert.Null(db.Set<RequestItem>().AsNoTracking().Single(x => x.RequestId == request).UsableAfter);

        version = await counter.VersionFor(resource);
        var operation = Guid.NewGuid();
        // Discard the first response and recover from the original request.
        using (var lost = await counter.PostOperation(confirm, revision, operation, version))
            Assert.Equal(HttpStatusCode.OK, lost.StatusCode);
        var retry = await counter.PostOperation(confirm, revision, operation, version);
        retry.EnsureSuccessStatusCode();
        Assert.True(retry.Headers.CacheControl?.NoStore);
        var receipt = await retry.Content.ReadFromJsonAsync<JsonElement>();
        var completed = await counter.GetFromJsonAsync<JsonElement>(resource);
        Assert.Equal("completed", completed.GetProperty("state").GetString());
        Assert.Equal(receipt.GetRawText(), completed.GetProperty("receipt").GetRawText());
        Assert.Equal("C001", receipt.GetProperty("customerId").GetString());
        Assert.Equal("A", receipt.GetProperty("storeId").GetString());
        Assert.Equal(db.Set<Completion>().AsNoTracking().Single(x => x.RequestId == request).ReceiptRef,
            receipt.GetProperty("receiptRef").GetString());
        var line = Assert.Single(receipt.GetProperty("lines").EnumerateArray());
        Assert.Equal((10, 9), (line.GetProperty("usableBefore").GetInt32(), line.GetProperty("usableAfter").GetInt32()));
        Assert.True(line.GetProperty("lowStock").GetBoolean());
        Assert.Equal((9, 24, initial + 1, movements + 1), (Usable("A"), Usable("B"),
            db.Set<Completion>().Count(), db.Set<StockMovement>().Count()));
        Assert.Equal(1, db.Set<AuditEvent>().Count(x => x.Action == "supply" && x.TargetRef == request));
        const string nine = "Store A · M101 · 9 usable units remaining";
        Warning(line, nine);
        await Availability("A", "M101", 14, 9, nine);
        var supplied = db.Set<RequestItem>().AsNoTracking().Where(x => x.RequestId == request);
        var snapshot = await supplied.SingleAsync();
        Assert.Equal(9, snapshot.UsableAfter);
        var deduction = await db.Set<StockMovement>().SingleAsync(x => x.ItemId == snapshot.ItemId);
        Assert.Equal(("A2", 1), (deduction.BatchId, deduction.Units));
        db.ChangeTracker.Clear();

        // Only the disposable fixture writer replenishes stock. Never change a supplied batch.
        var extra = new StockBatch
        {
            BatchId = "A77", LotCode = "A77", StoreId = "A", MedicineId = "M101",
            ExpiresOn = day, OnHand = 1
        };
        db.Add(extra);
        await db.SaveChangesAsync();
        try
        {
            await Availability("A", "M101", 15, 10, null);
            using var replay = await counter.PostOperation(confirm, revision, operation, version);
            replay.EnsureSuccessStatusCode();
            Assert.Equal(receipt.GetRawText(), await replay.Content.ReadAsStringAsync());
            Assert.Equal(9, (await supplied.SingleAsync()).UsableAfter);
            Assert.Equal((10, 24, initial + 1, movements + 1), (Usable("A"), Usable("B"),
                db.Set<Completion>().Count(), db.Set<StockMovement>().Count()));
            extra.OnHand = 2;
            await db.SaveChangesAsync();
            await Availability("A", "M101", 16, 11, null);
        }
        finally
        {
            db.Remove(extra);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }
        await Availability("A", "M101", 14, 9, nine);
        using var history = new HttpRequestMessage(HttpMethod.Get, "/api/v1/customers/C001/medication-history");
        history.Headers.Add("X-Request-Id", await open(counter));
        var entries = (await (await counter.SendAsync(history)).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("entries").EnumerateArray().ToArray();
        var item = db.Set<RequestItem>().AsNoTracking().Single(x => x.RequestId == request);
        Assert.Single(entries, x => x.GetProperty("reference").GetString() == item.ItemId);
        using (var manager = await login("manager", "K51manager"))
        {
            // US07: the split-batch receipt, later sale and replayed HTTP confirmation each count once.
            var report = await manager.GetFromJsonAsync<JsonElement>("/api/v1/reports/prescriptions" +
                "?from=2027-01-15&to=2027-01-15&customerId=C001&medicineId=M101");
            Assert.Equal(3, report.GetProperty("totalPrescriptions").GetInt32());
            Assert.Equal(7, report.GetProperty("totalUnits").GetInt32());
            var rows = report.GetProperty("rows").EnumerateArray().ToArray();
            Assert.Equal(3, rows.Length);
            var split = db.Set<Completion>().AsNoTracking().Single(x => x.RequestId == "split69");
            Assert.Equal(2, db.Set<StockMovement>().Count(x => x.ItemId == "split69"));
            Assert.Equal(5, Assert.Single(rows, x => x.GetProperty("receiptRef").GetString() == split.ReceiptRef)
                .GetProperty("units").GetInt32());
            var live = Assert.Single(rows, x => x.GetProperty("receiptRef").GetString() ==
                receipt.GetProperty("receiptRef").GetString());
            Assert.Equal(1, live.GetProperty("units").GetInt32());
            Assert.Equal("A", live.GetProperty("storeId").GetString());
            Assert.Equal(receipt.GetProperty("completedAt").GetDateTime(), live.GetProperty("completedAt").GetDateTime());
            await Error(await manager.PostOperation(confirm, revision, operation, version), 403, "accessDenied");
            (await manager.PostAsync(session + "/logout", null)).EnsureSuccessStatusCode();
        }

        Assert.True(await new GrantMaintenance(db).AddAsync(
            new("K67counter", "K51inventory", "counter", "A", clock.Now.UtcDateTime, null)));
        using var other = await login("inventory", "K67counter");
        var a = await Select(counter, "M103");
        var b = await Select(other, "M103");
        var race = await Task.WhenAll(counter.PostOperation(a + "/confirm", revision),
            other.PostOperation(b + "/confirm", revision));
        var winner = Assert.Single(race, x => x.StatusCode == HttpStatusCode.OK);
        var last = await winner.Content.ReadFromJsonAsync<JsonElement>();
        var lastLine = Assert.Single(last.GetProperty("lines").EnumerateArray());
        Assert.Equal(0, lastLine.GetProperty("usableAfter").GetInt32());
        const string zero = "Store A · M103 · 0 usable units remaining";
        Warning(lastLine, zero);
        await Availability("A", "M103", 0, 0, zero);
        await Error(Assert.Single(race, x => x.StatusCode == HttpStatusCode.Conflict), 409, "insufficientStock");
        Assert.Equal(0, db.Set<StockBatch>().Single(x => x.BatchId == "last67").OnHand);
        Assert.Equal(initial + 2, db.Set<Completion>().Count());
        Assert.Equal(1, db.Set<StockMovement>().Count(x => x.BatchId == "last67"));
        (await other.PostAsync(session + "/logout", null)).EnsureSuccessStatusCode();

        // A valid ticket for another store cannot disclose the original receipt.
        (await counter.PutAsJsonAsync(session + "/workspace", new { grantIds = new[] { "K51B" } })).EnsureSuccessStatusCode();
        counter.DefaultRequestHeaders.Remove("X-Context-Version");
        counter.DefaultRequestHeaders.Add("X-Context-Version", "3");
        var csrf = await counter.GetFromJsonAsync<JsonElement>(session + "/csrf");
        counter.DefaultRequestHeaders.Remove("X-CSRF-Token");
        counter.DefaultRequestHeaders.Add("X-CSRF-Token", csrf.GetProperty("token").GetString());
        await Error(await counter.GetAsync(resource), 404, "notFound");
        await Error(await counter.PostOperation(confirm, revision, operation, version), 404, "notFound");
        Assert.Equal(24, Usable("B"));
        await Availability("B", "M101", 24, 24, null);
        Assert.Equal(9, (await supplied.SingleAsync()).UsableAfter);
    }
}
