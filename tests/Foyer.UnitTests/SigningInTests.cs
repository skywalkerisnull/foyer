using Foyer.Host.Accounts;

namespace Foyer.UnitTests;

public class SigningInTests
{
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
}
