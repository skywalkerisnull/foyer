using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Prospera.Server.Feeds;

namespace Prospera.UnitTests.Feeds;

/// <summary>What was typed to connect a feed: opened by its own connection with its own keys, and by nothing else.</summary>
public sealed class FeedSecretsTests
{
    private static readonly Dictionary<string, string> Typed = new() { ["api_key"] = "bsk_invented_0123456789" };

    private readonly FeedSecrets secrets = new(new EphemeralDataProtectionProvider());

    [Fact]
    public void It_comes_back_for_its_own_connection_and_is_not_there_to_read()
    {
        var connection = Guid.NewGuid();
        var stored = secrets.Protect(connection, Typed);

        Assert.Equal(Typed, secrets.Open(connection, stored));
        Assert.DoesNotContain("bsk_", Encoding.UTF8.GetString(stored), StringComparison.Ordinal);
    }

    [Fact]
    public void Lost_keys_another_connection_and_nothing_at_all_ask_for_a_person()
    {
        var connection = Guid.NewGuid();
        var stored = secrets.Protect(connection, Typed);
        foreach (var open in (Action[])
            [() => new FeedSecrets(new EphemeralDataProtectionProvider()).Open(connection, stored), () => secrets.Open(Guid.NewGuid(), stored), () => secrets.Open(connection, null), () => secrets.Open(connection, [1, 2, 3])])
        {
            var lost = Assert.Throws<FeedException>(open);
            Assert.Equal(FeedTrouble.KeyLost, lost.Trouble);
            Assert.True(lost.Trouble.NeedsPerson());
            Assert.Null(lost.InnerException);
        }
    }
}
