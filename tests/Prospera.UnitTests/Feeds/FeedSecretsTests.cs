using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Prospera.Server.Feeds;

namespace Prospera.UnitTests.Feeds;

/// <summary>What was typed to connect a feed: opened by its own connection with its own keys, and by nothing else.</summary>
public sealed class FeedSecretsTests
{
    private static readonly Dictionary<string, string> Typed = new() { ["api_key"] = "bsk_invented_0123456789" };

    private readonly FeedSecrets secrets = new(new EphemeralDataProtectionProvider());

    /// <summary>Some companies make their ids of an account number, of which there are too few for a plain hash to hide.</summary>
    [Fact]
    public void Prints_of_ids_and_words_cannot_be_made_without_the_homes_key_and_another_key_reads_as_another_company()
    {
        var (one, other) = (new FeedPrints(1, new byte[32]), new FeedPrints(2, [.. Enumerable.Repeat((byte)7, 32)]));
        var read = new FeedRead([new(FeedIds.Of("redbark", "00114321-9")!, new(2026, 12, 1), -1_00, "Cafe")], new(2026, 12, 1), new(2026, 12, 2), Unread: [FeedIds.Print("unread id 00114321-10")]);
        var (kept, again, later) = (one.Of(read), one.Of(read), other.Of(read));

        Assert.Equal((kept.Rows[0].Id, kept.Unread![0]), (again.Rows[0].Id, again.Unread![0]));
        Assert.StartsWith("redbark.1:", kept.Rows[0].Id, StringComparison.Ordinal);
        Assert.StartsWith("redbark.2:", later.Rows[0].Id, StringComparison.Ordinal);
        Assert.NotEqual(kept.Rows[0].Id.Split(':')[1], read.Rows[0].Id.Split(':')[1]);
        Assert.NotEqual(kept.Rows[0].Id.Split(':')[1], later.Rows[0].Id.Split(':')[1]);
        Assert.NotEqual(read.Unread![0], kept.Unread[0]);
        Assert.NotEqual(one.Words("CAFE"), other.Words("CAFE"));
        Assert.True(new FeedPrints(int.MaxValue, new byte[32]).Of(read with { Rows = [new(FeedIds.Of(new string('x', FeedIds.ProviderMax), "1")!, new(2026, 12, 1), -1, "Cafe")] }).Rows[0].Id.Length <= FeedIds.Max);
    }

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

    [Fact]
    public void A_providers_id_of_an_account_is_not_there_to_read_either()
    {
        var connection = Guid.NewGuid();
        var stored = secrets.ProtectRef(connection, "062000-12345678");

        Assert.Equal("062000-12345678", secrets.OpenRef(connection, stored));
        Assert.DoesNotContain("12345678", Encoding.UTF8.GetString(stored), StringComparison.Ordinal);
        Assert.Equal(FeedTrouble.KeyLost, Assert.Throws<FeedException>(() => secrets.OpenRef(Guid.NewGuid(), stored)).Trouble);
        Assert.Equal(FeedTrouble.KeyLost, Assert.Throws<FeedException>(() => secrets.Open(connection, stored)).Trouble);
    }
}
