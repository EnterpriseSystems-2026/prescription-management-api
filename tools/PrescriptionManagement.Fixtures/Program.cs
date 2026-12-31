using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using PrescriptionManagement.Infrastructure.Persistence;

namespace PrescriptionManagement.Fixtures;

internal static class Program
{
    private const string Revision = "20261230081332_SupplyMovements";

    private static string Required(string key) =>
        Environment.GetEnvironmentVariable("PMS_FIXTURE_" + key) is { Length: > 0 } value
            ? value : throw new ArgumentException(key);

    public static int Main(string[] args)
    {
        var stage = "input";
        try
        {
            if (args is not (["create", _, _, _] or ["verify"] or ["retire"]) ||
                Required("ENV") != "local-disposable") throw new ArgumentException();
            var run = Required("RUN");
            var worker = Required("WORKER");
            var owner = Required("OWNER");
            var uuid = Guid.ParseExact(Required("UUID"), "D").ToString();
            if (!Regex.IsMatch(run, @"\A[0-9a-f]{16}\z") || !Regex.IsMatch(worker, @"\A[a-z0-9]{1,6}\z") ||
                !Regex.IsMatch(owner, @"\A[0-9a-f]{32}\z")) throw new ArgumentException();
            var name = "pmsfx" + run + worker;
            var user = name + "m";
            var builder = new MySqlConnectionStringBuilder
            {
                Server = "127.0.0.1", Port = ushort.Parse(Required("PORT"), CultureInfo.InvariantCulture),
                UserID = user, Password = Required("PASSWORD"), Pooling = false, SslMode = MySqlSslMode.VerifyCA,
                SslCa = Required("CA"), PersistSecurityInfo = false
            };
            if (builder.Port < 1024 || !File.Exists(builder.SslCa)) throw new ArgumentException();
            var profile = args[0] == "create" ? Profile.Load(args[1], args[2], args[3], Required("STAFF_PASSWORD")) : null;
            using var connection = new MySqlConnection(builder.ConnectionString);
            stage = "local identity";
            connection.Open();
            object? Scalar(string sql)
            {
                using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@owner", owner);
                command.Parameters.AddWithValue("@name", name);
                command.Parameters.AddWithValue("@user", user);
                return command.ExecuteScalar();
            }
            void CheckServer()
            {
                if (Scalar("SELECT @@server_uuid") as string != uuid ||
                    !string.Equals(Scalar("SELECT @@hostname") as string, Environment.MachineName, StringComparison.OrdinalIgnoreCase) ||
                    Scalar("SELECT CURRENT_USER()") as string != user + "@127.0.0.1" ||
                    Scalar("SELECT VERSION()") is not string version || !version.StartsWith("8.4.", StringComparison.Ordinal) ||
                    Scalar("SELECT 1 FROM information_schema.user_attributes WHERE user=@user AND host='127.0.0.1' " +
                        "AND BINARY attribute->>'$.marker'=BINARY @owner") == null)
                    throw new InvalidOperationException();
            }
            CheckServer();
            builder.Database = name;
            using var db = new PrescriptionContext(new DbContextOptionsBuilder<PrescriptionContext>()
                .UseMySQL(builder.ConnectionString).Options);
            if (profile != null)
            {
                stage = "new database";
                if (db.Database.GetMigrations().Last() != Revision || db.Database.HasPendingModelChanges())
                    throw new InvalidOperationException();
                // No caller-supplied SQL identifiers or reuse of an existing database.
                Scalar($"CREATE DATABASE `{name}` CHARACTER SET utf8mb4");
                connection.ChangeDatabase(name);
                Scalar("CREATE TABLE fixture_owner (id INT PRIMARY KEY, marker CHAR(32) BINARY, " +
                    "profile VARCHAR(16), clock_utc DATETIME, revision VARCHAR(64))");
                using var insert = new MySqlCommand("INSERT INTO fixture_owner VALUES (1,@marker,@profile,@clock,@rev)", connection);
                insert.Parameters.AddWithValue("@marker", owner);
                insert.Parameters.AddWithValue("@profile", profile.Name);
                insert.Parameters.AddWithValue("@clock", profile.Clock);
                insert.Parameters.AddWithValue("@rev", Revision);
                insert.ExecuteNonQuery();
            }
            else connection.ChangeDatabase(name);

            stage = "database ownership";
            CheckServer();
            if (Scalar("SELECT DATABASE()") as string != name ||
                Scalar("SELECT 1 FROM fixture_owner WHERE id=1 AND BINARY marker=BINARY @owner") == null)
                throw new InvalidOperationException();
            if (args[0] == "retire")
            {
                Scalar($"DROP DATABASE `{name}`");
                if (Scalar("SELECT 1 FROM information_schema.schemata WHERE schema_name=@name") != null)
                    throw new InvalidOperationException();
                Console.WriteLine($"Retired {name}");
                return 0;
            }

            db.Database.OpenConnection();
            using var check = db.Database.GetDbConnection().CreateCommand();
            check.CommandText = "SELECT CONCAT(@@server_uuid, '/', DATABASE(), '/', CURRENT_USER(), '/', marker) " +
                "FROM fixture_owner WHERE id=1";
            if (check.ExecuteScalar() as string != $"{uuid}/{name}/{user}@127.0.0.1/{owner}")
                throw new InvalidOperationException();
            if (profile != null)
            {
                stage = "migration";
                db.Database.Migrate();
            }
            stage = "revision";
            if (Scalar("SELECT revision FROM fixture_owner WHERE id=1") as string != Revision ||
                !db.Database.GetMigrations().SequenceEqual(db.Database.GetAppliedMigrations()) ||
                db.Database.GetMigrations().Last() != Revision) throw new InvalidOperationException();

            if (profile != null)
            {
                stage = "load";
                using var transaction = db.Database.BeginTransaction();
                profile.Seed(db);
                db.SaveChanges();
                db.ChangeTracker.Clear();
                profile.Check(db);
                Profile.Verify(db, profile.Name, profile.Clock);
                transaction.Commit();
            }
            stage = "verification";
            var selected = (string)Scalar("SELECT profile FROM fixture_owner WHERE id=1")!;
            var clock = (DateTime)Scalar("SELECT clock_utc FROM fixture_owner WHERE id=1")!;
            Profile.Verify(db, selected, clock);
            Console.WriteLine($"Verified {name} profile={selected} clock={clock:yyyy-MM-ddTHH:mm:ss}Z fixtures=1.0 migration={Revision}");
            return 0;
        }
        catch (Exception ex)
        {
            // Never echo connection strings, fixture values or database diagnostics.
            Console.Error.WriteLine($"Fixture operation failed at {stage} ({ex.GetType().Name}, MySQL {(ex as MySqlException)?.Number}).");
            return 1;
        }
    }
}
