using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;

namespace PrescriptionManagement.Api.Authentication;

internal sealed class SessionSecurity(IDataProtectionProvider keys) : ISessionSecurity
{
    private readonly IDataProtector tickets = keys.CreateProtector("Drugs4U.StaffSession.v1");
    public string Normalise(string username) => new UpperInvariantLookupNormalizer().NormalizeName(username.Trim())!;
    public string Issue(string stamp) => tickets.Protect(Guid.NewGuid().ToString("N") + stamp);

    public bool MatchesStamp(string ticket, string? stamp)
    {
        if (string.IsNullOrWhiteSpace(stamp)) return false;
        try
        {
            var payload = tickets.Unprotect(ticket);
            return payload.Length > 32 && payload[32..] == stamp;
        }
        catch (CryptographicException) { return false; }
    }

    private readonly PasswordHasher<StaffAccount> hasher = new();
    private readonly StaffAccount dummy = CreateDummy();

    private static StaffAccount CreateDummy()
    {
        var account = new StaffAccount { IdentityRef = "unmapped", NormalizedUserName = "", PasswordHash = "", SecurityStamp = "" };
        account.PasswordHash = new PasswordHasher<StaffAccount>().HashPassword(account, Guid.NewGuid().ToString());
        return account;
    }

    public bool Verify(StaffAccount? account, string password)
    {
        var candidate = account ?? dummy;
        var result = hasher.VerifyHashedPassword(candidate, candidate.PasswordHash, password);
        return result != PasswordVerificationResult.Failed && account is { Enabled: true };
    }
}
