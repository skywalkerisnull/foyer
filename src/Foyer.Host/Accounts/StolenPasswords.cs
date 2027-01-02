using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;

namespace Foyer.Host.Accounts;

/// <summary>
/// Whether a password is in a known breach, which thieves try first. Pwned Passwords is asked with the first five characters of its hash, which thousands share, and answers with all of those; padding hides
/// from whoever watches the line how many that was. <c>Auth:AskAboutPasswords=false</c> keeps even that at home, and the list that comes with Foyer is used alone.
/// </summary>
internal sealed class StolenPasswords(IHttpClientFactory clients, IConfiguration configuration, ILogger<StolenPasswords> log)
{
    public const string Client = "pwned-passwords", AskKey = "Auth:AskAboutPasswords";
    public static readonly Uri Address = new("https://api.pwnedpasswords.com/range/");

    /// <summary>The commonest that are long enough to be taken at all.</summary>
    private static readonly FrozenSet<string> Commonest = ((string[])
    [
        "123456789012", "1234567890123", "12345678901234", "123456789012345", "1234567890123456", "12345678901234567890", "012345678901", "0123456789012", "111111111111", "000000000000", "121212121212", "123123123123",
        "112233445566", "123456123456", "123456654321", "987654321012", "1qaz2wsx3edc", "1q2w3e4r5t6y", "q1w2e3r4t5y6", "zaq12wsxcde3", "1qazxsw23edc", "qwertyuiop12", "qwertyuiop123", "qwertyuiop[]", "qwertyuiopasdf",
        "qwertyuiopasdfghjklzxcvbnm", "qwerty123456", "qwerty1234567", "qwertyqwerty", "asdfghjkl123", "asdfghjklzxcvbnm", "zxcvbnm12345", "abcdefghijkl", "abcdefghijklmnop", "abcdefghijklmnopqrstuvwxyz", "abc123abc123", "abcd12345678",
        "aaaaaaaaaaaa", "passwordpassword", "password1234", "password12345", "password123456", "password123!", "password1234!", "mypassword123", "mypassword1234", "thisismypassword", "passw0rd1234", "p@ssw0rd1234", "p@ssword1234",
        "administrator", "administrator1", "adminadmin123", "admin1234567", "letmeinletmein", "letmein12345", "welcome12345", "welcome123456", "changeme1234", "iloveyou1234", "iloveyou12345", "iloveyouforever", "iloveyousomuch",
        "correcthorsebatterystaple", "correct horse battery staple", "footballfootball", "football1234", "baseball1234", "sunshine1234", "princess1234", "superman1234", "unbelievable", "internationale", "foyerfoyerfoyer",
    ]).ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public async Task<PasswordSays> OfAsync(string password, CancellationToken ct)
    {
        if (Commonest.Contains(password)) return PasswordSays.Stolen;
        if (configuration.GetValue<bool?>(AskKey) == false) return PasswordSays.Fine;
        // What the list is kept by, and no protection of anything here.
#pragma warning disable CA5350
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
#pragma warning restore CA5350
        try
        {
            using var asks = new HttpRequestMessage(HttpMethod.Get, new Uri(Address, hash[..5])) { Headers = { { "Add-Padding", "true" }, { "User-Agent", "Foyer" } } };
            // Few passwords begin with these five characters, so they're in no trace.
            asks.Options.Set(Calendar.WebCalendars.Secret, true);
            using var got = await clients.CreateClient(Client).SendAsync(asks, ct);
            got.EnsureSuccessStatusCode();
            // Each line is the rest of a hash and how often it was seen. Padding was seen no times.
            return (await got.Content.ReadAsStringAsync(ct)).Split('\n').Select(l => l.Trim().Split(':')).Any(l => l.Length == 2 && l[0].Equals(hash[5..], StringComparison.OrdinalIgnoreCase) && l[1] != "0") ? PasswordSays.Stolen : PasswordSays.Fine;
        }
        catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            log.LogWarning("Pwned Passwords couldn't be asked: {Kind}. It's asked again at their next sign-in.", e.GetType().Name);
            return PasswordSays.NotLookedUp;
        }
    }
}
