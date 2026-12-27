using System.Reflection;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server;
using Prospera.Server.StartAgain;

namespace Prospera.UnitTests;

/// <summary>What each migration has to say about what was cleared before it (<see cref="CopiesFitAttribute"/>).</summary>
public sealed class MigrationTests
{
    /// <summary>Those from before anything could be cleared. Never add one: put the attribute on the new migration instead.</summary>
    private static readonly string[] Before =
    [
        "20261225100002_Initial",
        "20261225101811_Accounts",
        "20261225102516_Transactions",
        "20261225103105_Transfers",
        "20261225103948_Imports",
        "20261225104641_ImportRowsLeftOut",
        "20261225111429_AddForecastTerms",
        "20261225112243_AddRecurring",
        "20261225113140_AddSplits",
        "20261225115645_AddBudgets",
        "20261225120039_AddRecurringDismissals",
        "20261225120542_AddForecastItemLinks",
        "20261225123117_LetEnvelopesTakeOver",
        "20261225123825_AddRecurringAmounts",
        "20261225130454_AddScenarios",
        "20261225214504_AddGoals",
        "20261225220052_AddEnvelopeGoals",
        "20261226101334_AddOffsetDates",
        "20261226120000_AddHouseholdVersion",
        "20261226133333_AddHoldings",
        "20261226144950_AddAssistantAccess",
        "20261226161338_AddReconciliations",
        "20261226164822_ImportFileFirst",
        "20261226173137_ImportAmounts",
        "20261226184433_AddSharedSpending",
        "20261226210409_KeepOwedOpenings",
        "20261227100000_CountWritesFromAnywhere",
        "20261227131238_RememberSentForms",
        "20261227171111_ZoneOfABill",
    ];

    [Fact]
    public void Every_migration_says_whether_older_copies_still_fit()
    {
        var silent = typeof(ProsperaModule).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Migration)) && t.GetCustomAttribute<CopiesFitAttribute>() is not { Because.Length: > 0 })
            .Select(t => t.GetCustomAttribute<MigrationAttribute>()!.Id).Order(StringComparer.Ordinal).ToList();

        Assert.True(Before.SequenceEqual(silent), $"Put [CopiesFit(true or false, because: \"…\")] on {string.Join(", ", silent.Except(Before))}: can what was cleared before it still be put back after it?");
    }

    [Fact]
    public void A_copy_fits_when_every_migration_since_says_so()
    {
        var known = new Dictionary<string, TypeInfo>
        {
            ["1"] = typeof(Silent).GetTypeInfo(), ["2"] = typeof(Fits).GetTypeInfo(), ["3"] = typeof(DoesNot).GetTypeInfo(), ["4"] = typeof(Silent).GetTypeInfo(), ["5"] = typeof(Fits).GetTypeInfo(),
        };
        bool Allows(string then, string now) => CopiesFitAttribute.Allows(then.Select(c => c.ToString()).ToList(), now.Select(c => c.ToString()).ToList(), known);

        Assert.True(Allows("1", "1"));
        Assert.True(Allows("1", "125"));
        Assert.False(Allows("1", "123"));
        Assert.False(Allows("1", "124"));
        // One that came later with an earlier date.
        Assert.False(Allows("125", "1245"));
        // Not known to this server, there no more, or a copy that doesn't say.
        Assert.False(Allows("1", "19"));
        Assert.False(Allows("12", "1"));
        Assert.False(Allows("", "2"));
    }

    private sealed class Silent;

    [CopiesFit(true, because: "Example.")]
    private sealed class Fits;

    [CopiesFit(false, because: "Example.")]
    private sealed class DoesNot;
}
