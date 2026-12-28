using Prospera.Server.Holdings.Reports;

namespace Prospera.UnitTests.Holdings;

/// <summary>Which shares account a report goes into, where each adult can have an account with the broker.</summary>
public sealed class BrokerAccountsTests
{
    private static readonly Guid Hers = Guid.NewGuid(), His = Guid.NewGuid();

    private static ILookup<Guid, string> Known(params (Guid Account, string Print)[] known) => known.ToLookup(k => k.Account, k => k.Print);

    [Fact]
    public void A_report_of_another_of_the_brokers_accounts_is_asked_about()
    {
        var known = Known((Hers, "a"));
        Assert.False(BrokerAccounts.IsOther(["a"], known, Hers));
        Assert.True(BrokerAccounts.IsOther(["b"], known, Hers));
        // One of two is new.
        Assert.True(BrokerAccounts.IsOther(["a", "b"], known, Hers));
        // It went into hers before, and nothing into his.
        Assert.True(BrokerAccounts.IsOther(["a"], known, His));
        Assert.False(BrokerAccounts.IsOther(["b"], known, His));
        // Nothing to go by.
        Assert.False(BrokerAccounts.IsOther([], known, Hers));
        Assert.False(BrokerAccounts.IsOther(["a"], Known(), Hers));
    }

    [Fact]
    public void The_account_is_chosen_only_when_nothing_speaks_against_it()
    {
        Assert.Equal(Hers, BrokerAccounts.Choose(["a"], Known(), [Hers]));
        Assert.Null(BrokerAccounts.Choose(["b"], Known((Hers, "a")), [Hers]));
        Assert.Null(BrokerAccounts.Choose(["a"], Known(), [Hers, His]));
        Assert.Equal(His, BrokerAccounts.Choose(["b"], Known((Hers, "a"), (His, "b")), [Hers, His]));
        // Its account is closed, and the one that is left isn't it.
        Assert.Null(BrokerAccounts.Choose(["a"], Known((Hers, "a")), [His]));
        Assert.Null(BrokerAccounts.Choose([], Known((Hers, "a")), [Hers, His]));
        Assert.Null(BrokerAccounts.Choose(["a"], Known(), []));
    }
}
