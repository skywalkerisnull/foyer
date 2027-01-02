using Foyer.Tests;

namespace Foyer.IntegrationTests.HomesApart;

public sealed class ByNothing(Services services) : TwoHomes(services, Guard.Neither);

/// <summary>That the two-home test would find it: with a guard taken out, it has to say so.</summary>
public sealed class WithoutTests(ByNothing homes, ITestOutputHelper output) : IClassFixture<ByNothing>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The filter of a part's tables is what holds them, when no policy does.</summary>
    [Theory]
    [InlineData("foyer")]
    [InlineData("mise")]
    [InlineData("prospera")]
    [InlineData("potager")]
    [InlineData("tablinum")]
    [InlineData("feeding")]
    public async Task Without_either_the_others_are_seen(string part)
    {
        var (checks, _) = await ReadingTests.AskTheApiAsync(homes, m => m.Part == part, Ct);
        output.WriteLine($"{checks.Wrong.Count} found, such as:");
        foreach (var wrong in checks.Wrong.Take(5)) output.WriteLine(wrong);
        Assert.Contains(checks.Wrong, w => w.Contains("shows theirs", StringComparison.Ordinal));
        Assert.Contains(checks.Wrong, w => w.Contains("isn't as it is without them", StringComparison.Ordinal));
        Assert.Contains(checks.Wrong, w => w.Contains("isn't as if nobody had it", StringComparison.Ordinal));
    }

    /// <summary>A change to one of theirs is written down by PostgreSQL, whatever the answer says.</summary>
    [Fact]
    public async Task Without_either_the_others_are_changed()
    {
        using var api = await homes.ApiAsync(homes.Foyer);
        var recipe = homes.Own.Pick([("id", "mise.recipes")], 3)["id"];
        await Answers.AskAsync(api, new Ask("", "DELETE", $"/mise/v1/recipes/{Ask.Marked(recipe)}").Request(Theirs.IdOf), Ct);
        Assert.Contains(await homes.TouchedAsync(), t => t.StartsWith("mise.recipes ", StringComparison.Ordinal));
    }
}

/// <summary>One policy less, on a table of each part's.</summary>
public sealed class WithoutAPolicyTests(ByPolicies homes, ITestOutputHelper output) : IClassFixture<ByPolicies>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("foyer", "home.people")]
    [InlineData("mise", "mise.recipes")]
    [InlineData("prospera", "prospera.accounts")]
    [InlineData("potager", "potager.beds")]
    [InlineData("tablinum", "tablinum.things")]
    [InlineData("feeding", "feeding.SolidFoods")]
    public async Task Without_one_tables_policy_its_found(string part, string table)
    {
        await homes.AskAsync($"ALTER TABLE {Rows.Quoted(table)} DISABLE ROW LEVEL SECURITY");
        try
        {
            var (checks, _) = await ReadingTests.AskTheApiAsync(homes, m => m.Part == part, Ct);
            output.WriteLine($"{checks.Wrong.Count} found, such as:");
            foreach (var wrong in checks.Wrong.Take(5)) output.WriteLine(wrong);
            Assert.Contains(checks.Wrong, w => w.Contains("shows theirs", StringComparison.Ordinal));
        }
        finally
        {
            await homes.AskAsync($"ALTER TABLE {Rows.Quoted(table)} ENABLE ROW LEVEL SECURITY");
        }
    }
}
