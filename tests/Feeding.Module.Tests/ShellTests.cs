using System.Net;

namespace Feeding.Module.Tests;

public class ShellTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_adult_opens_today_in_foyers_shell()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var adult = await app.SignInAsync("sam");
        var page = await adult.GetAsync("/feeding/today", Ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync(Ct);
        Assert.Contains("data-area=\"feeding\"", html);
        Assert.Contains("<h1 class=\"unseen\">Today</h1>", html);
        Assert.DoesNotContain("blazor", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_child_is_told_nothing_is_there()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var child = await app.SignInAsync("child-robin");
        Assert.Equal(HttpStatusCode.NotFound, (await child.GetAsync("/feeding/today", Ct)).StatusCode);
    }

    [Fact]
    public async Task Signed_out_goes_to_sign_in()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var nobody = app.NewBrowser();
        var answer = await nobody.GetAsync("/feeding/today", Ct);
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        Assert.StartsWith(containers.Issuer, answer.Headers.Location!.ToString());
    }
}
