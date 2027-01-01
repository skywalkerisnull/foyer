namespace Foyer.Tests;

public sealed class AboutPageTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task About_says_which_build_is_running_to_whoever_uses_it()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var child = await foyer.SignInAsync("child");
        var page = await child.GetStringAsync("/about", Ct);
        Assert.Contains("About Foyer", page);
        Assert.Contains("<dt>Version</dt>", page);
    }
}
