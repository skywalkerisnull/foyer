using Foyer.Host.Accounts;

namespace Foyer.UnitTests;

public class SigningInTests
{
    /// <summary>The mark of who runs Foyer is given by the server's first code and the server's command. A page that gave it would be a way for an adult to take the whole of Foyer.</summary>
    [Fact]
    public void Nothing_else_says_who_runs_Foyer()
    {
        var root = AppContext.BaseDirectory[..AppContext.BaseDirectory.IndexOf($"{Path.DirectorySeparatorChar}tests{Path.DirectorySeparatorChar}", StringComparison.Ordinal)];
        var gives = Directory.EnumerateFiles(Path.Combine(root, "src", "Foyer.Host"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal)).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), @"(?<!Policies)\.RunsFoyer(\s*=[^=>]|,)")).Select(f => Path.GetFileName(f)).Order();
        Assert.Equal(["FirstPerson.cs", "FoyerCommand.cs"], gives);
    }

    [Theory]
    [InlineData("Alex", "alex")]
    [InlineData("Zoë", "zoe")]
    [InlineData("Jo Ann", "joann")]
    [InlineData("D'Arcy-2", "darcy2")]
    [InlineData("Ж", "person")]
    [InlineData("X", "personx")]
    [InlineData("Admin", "admin2")]
    [InlineData("Sam", "sam3")]
    public void A_username_is_made_from_the_name(string name, string username) => Assert.Equal(username, Usernames.From(name, u => u is "sam" or "sam2"));

    [Fact]
    public void A_long_name_still_makes_one_that_may_be_used()
    {
        var made = Usernames.From(new string('a', 200), u => u.Length <= AccountRules.UsernameMax - 4);
        Assert.InRange(made.Length, 2, AccountRules.UsernameMax);
    }

    [Theory]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 26_0 like Mac OS X) AppleWebKit/605.1.15 Mobile/15E148 Safari/604.1", false, "phone", "iPhone")]
    [InlineData("Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 Chrome/149.0.0.0 Mobile Safari/537.36", false, "phone", "Android phone")]
    [InlineData("Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 Chrome/149.0.0.0 Safari/537.36", false, "tablet", "Android tablet")]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 Version/26.0 Safari/605.1.15", false, "computer", "Mac")]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 Version/26.0 Safari/605.1.15", true, "tablet", "iPad")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/149.0.0.0 Safari/537.36", true, "computer", "Windows computer")]
    [InlineData("Mozilla/5.0 (X11; CrOS x86_64 14541.0.0) AppleWebKit/537.36 Chrome/149.0.0.0 Safari/537.36", false, "computer", "Chromebook")]
    [InlineData("", false, "computer", "Computer")]
    public void A_device_is_called_what_people_call_it(string says, bool tablet, string word, string name) => Assert.Equal(new DeviceKind(word, name), DeviceKind.Of(says, tablet));

    [Theory]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 26_0 like Mac OS X) AppleWebKit/605.1.15 Version/26.0 Mobile/15E148 Safari/604.1", "iPhone, Safari")]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 26_0 like Mac OS X) AppleWebKit/605.1.15 CriOS/149.0 Mobile/15E148 Safari/604.1", "iPhone, Chrome")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/149.0.0.0 Safari/537.36 Edg/149.0.0.0", "Windows computer, Edge")]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64; rv:150.0) Gecko/20100101 Firefox/150.0", "Linux computer, Firefox")]
    [InlineData("<script>", "Computer")]
    public void Where_somebody_is_signed_in_says_the_browser_too(string says, string name) => Assert.Equal(name, DeviceKind.Of(says, false).Said(says));

    /// <summary>The owner was asked. Ten minutes instead is one line, in <see cref="AskAgain"/>.</summary>
    [Fact]
    public void What_would_give_an_account_away_asks_every_time()
    {
        var now = new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var session = new SessionEntity { Id = Guid.Empty, Methods = ["hwk"], ProvedAt = now };
        Assert.All(Enum.GetValues<Act>(), a => Assert.True(AskAgain.Asks(a, session, now) && AskAgain.Asks(a, session, now.AddSeconds(-5)), a.ToString()));
    }

    [Theory]
    [InlineData(null, "Not used yet")]
    [InlineData("2027-01-01T14:30:00Z", "Used today")]
    [InlineData("2027-01-01T13:30:00Z", "Used 1 January")]
    [InlineData("2026-12-28T00:00:00Z", "Used 28 December 2026")]
    public void When_a_way_in_was_used_is_by_their_own_clock(string? at, string says) => Assert.Equal(says,
        AccountPages.Used(at is null ? null : DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture), TimeZoneInfo.CreateCustomTimeZone("x", TimeSpan.FromHours(10), "x", "x"), new(2027, 1, 2, 3, 0, 0, TimeSpan.Zero)));

    [Theory]
    [InlineData("{}", "iPhone 2")]
    [InlineData("{\"authenticatorAttachment\":\"platform\"}", "iPhone 2")]
    [InlineData("{\"authenticatorAttachment\":\"cross-platform\"}", "Another device")]
    [InlineData("{\"authenticatorAttachment\":7}", "iPhone 2")]
    [InlineData("[]", "iPhone 2")]
    [InlineData("no", "iPhone 2")]
    public void A_new_way_in_is_named_after_what_its_on(string answer, string name) => Assert.Equal(name, AccountPages.NewName(answer, new("phone", "iPhone"), ["iphone"]));
}
