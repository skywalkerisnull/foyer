using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.Tests;

/// <summary>A form that comes back refused takes the person to the first thing wrong: js/foyer.js for every part, on a phone as small as an iPhone SE less Safari's own bars.</summary>
internal static class Landing
{
    public const int Width = 390, Height = 550;

    /// <summary>With LANDING_SHOTS set to a folder, a picture is put there to look at.</summary>
    public static async Task LandsOnAsync(this IPage page, string wrong)
    {
        var there = page.Locator(wrong);
        await Expect(there).ToBeFocusedAsync();
        // Not only within the window: the tabs are over the bottom of it.
        for (var tries = 0; !await there.EvaluateAsync<bool>("el => { const r = el.getBoundingClientRect(), at = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2); return !!at && el.contains(at); }"); tries++)
        {
            Assert.True(tries < 25, $"Out of sight: {wrong}");
            await page.WaitForTimeoutAsync(100);
        }

        if (Environment.GetEnvironmentVariable("LANDING_SHOTS") is not { Length: > 0 } folder) return;
        await page.WaitForFunctionAsync("() => !document.getAnimations().some(a => a.playState === 'running')");
        await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"{new Uri(page.Url).AbsolutePath.Trim('/').Replace('/', '-')}-{DateTime.UtcNow:HHmmssff}.png") });
    }
}
