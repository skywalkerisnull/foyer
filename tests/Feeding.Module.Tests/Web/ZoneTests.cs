using System.Net.Http.Json;

namespace Feeding.Module.Tests.Web;

/// <summary>Where home is, is Foyer's setting, and holds from when it's changed (Foyer's ADR-0008).</summary>
public class ZoneTests(Containers containers)
{
    [Theory, InlineData(false), InlineData(true)]
    public async Task A_new_time_zone_is_used_without_a_restart(bool split)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await FeedingApp.StartAsync(containers, null, split);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        Assert.Contains("data-zone=\"Australia/Brisbane\"", await browser.PageAsync("/feeding/today"));
        using var set = await api.PutAsJsonAsync("/v1/settings/home.time_zone", new { value = "Australia/Perth" }, ct);
        Assert.True(set.IsSuccessStatusCode, await set.Content.ReadAsStringAsync(ct));
        string page;
        for (var tries = 0; !(page = await browser.PageAsync("/feeding/today")).Contains("data-zone=\"Australia/Perth\"", StringComparison.Ordinal) && tries < 20; tries++) await Task.Delay(500, ct);
        Assert.Contains("data-zone=\"Australia/Perth\"", page);
        Assert.Contains("data-zone=\"Australia/Perth\"", await browser.PageAsync("/feeding/log/feed"));
    }
}
