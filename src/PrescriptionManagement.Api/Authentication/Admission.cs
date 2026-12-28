using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using PrescriptionManagement.Api.Persistence;

namespace PrescriptionManagement.Api.Authentication;

public sealed class SessionLimits
{
    public int IdleMinutes { get; set; } = 15;
    public int AbsoluteMinutes { get; set; } = 480;
    public int Failures { get; set; } = 5;
    public int AttemptsPerMinute { get; set; } = 30;
}

// Reserve a failure slot before password verification so parallel attempts cannot bypass the cap.
public sealed class Admission(TimeProvider clock, SessionLimits limits)
{
    private readonly object gate = new();
    private sealed record Slot(long Order, DateTimeOffset Expires);
    private long sequence;
    private readonly Dictionary<string, List<Slot>> windows = new();
    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);

    public int Enter(string login, string source, out Action success)
    {
        var user = "u" + Digest(login);
        var ip = "s" + Digest(source);
        success = () => { };
        lock (gate)
        {
            var now = clock.GetUtcNow();
            foreach (var pair in windows.ToArray())
            {
                pair.Value.RemoveAll(t => t.Expires <= now);
                if (pair.Value.Count == 0) windows.Remove(pair.Key);
            }
            if (windows.Count >= 8192) return 60;
            if (!windows.TryGetValue(ip, out var attempts)) windows[ip] = attempts = [];
            if (!windows.TryGetValue(user, out var failures)) windows[user] = failures = [];
            var retry = now;
            if (attempts.Count >= limits.AttemptsPerMinute) retry = attempts[0].Expires;
            else attempts.Add(new Slot(++sequence, now.AddMinutes(1)));
            if (failures.Count >= limits.Failures && failures[0].Expires > retry) retry = failures[0].Expires;
            if (retry > now) return (int)Math.Ceiling((retry - now).TotalSeconds);
            var reservation = new Slot(++sequence, now.AddMinutes(15));
            failures.Add(reservation);
            success = () =>
            {
                lock (gate)
                {
                    // A successful attempt must not clear later attempts sharing its clock tick.
                    failures.RemoveAll(t => t.Order <= reservation.Order);
                }
            };
            return 0;
        }
    }

    private string Digest(string value) =>
        Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(value)));
}

public sealed class CredentialVerifier
{
    private readonly PasswordHasher<StaffAccount> hasher = new();
    private readonly StaffAccount dummy = new()
    {
        IdentityRef = "unmapped", NormalizedUserName = "", PasswordHash = "", SecurityStamp = ""
    };

    public CredentialVerifier()
    {
        dummy.PasswordHash = hasher.HashPassword(dummy, Guid.NewGuid().ToString());
    }

    public bool Verify(StaffAccount? account, string password)
    {
        var candidate = account ?? dummy;
        var result = hasher.VerifyHashedPassword(candidate, candidate.PasswordHash, password);
        return result != PasswordVerificationResult.Failed && account is { Enabled: true };
    }
}
