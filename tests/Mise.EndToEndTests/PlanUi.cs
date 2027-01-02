using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>Shared steps for the plan screens.</summary>
public static class PlanUi
{
    /// <summary>What the shopping list says for 10 g a serve: kilos from 1,000 g, which it reaches once other tests have added enough people.</summary>
    public static string TenGramsEach(int serves) =>
        serves < 100 ? $"{serves * 10} g" : $"{Mise.Server.Recipes.QuantityFormatter.Format(serves / 100.0)} kg";

    /// <summary>Holds the next request matching <paramref name="glob"/> for a second and a half, as a slow phone would; later ones go straight through.</summary>
    public static async Task SlowFirstAsync(IPage page, string glob)
    {
        var seen = 0;
        await page.RouteAsync(glob, async route =>
        {
            if (Interlocked.Increment(ref seen) == 1) await Task.Delay(1500);
            try
            {
                await route.ContinueAsync();
            }
            catch (PlaywrightException)
            {
                // The page gave up on it for a newer one.
            }
        });
    }

    /// <summary>Today in Brisbane, as yyyy-MM-dd (the app's configured zone).</summary>
    public static string Today()
    {
        return DateOnly.FromDateTime(Now()).ToString("yyyy-MM-dd");
    }

    /// <summary>The time there.</summary>
    public static DateTime Now() => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane")).DateTime;

    /// <summary>The Saturday that starts the week holding <paramref name="date"/>, as yyyy-MM-dd.</summary>
    public static string WeekOf(string date)
    {
        var d = DateOnly.Parse(date);
        return d.AddDays(-(((int)d.DayOfWeek - (int)DayOfWeek.Saturday + 7) % 7)).ToString("yyyy-MM-dd");
    }

    /// <summary>The add-meal panel, open on the page.</summary>
    public static ILocator Panel(IPage page) => page.Locator("dialog[open].panel-dialog");

    /// <summary>
    /// Plans <paramref name="title"/> through the add panel's page: opens /plan/{week}/add for the day, slot and kind
    /// (searching for a recipe by its title), chooses the row, sets the servings and presses Plan or the vote button.
    /// </summary>
    public static async Task PlanAsync(IPage page, string baseUrl, string date, string kind, string title, int slot = 3,
        string? servings = null, string mode = "plan")
    {
        var week = WeekOf(date);
        var url = $"{baseUrl}/mise/plan/{week}/add?date={date}&slot={slot}&kind={kind}";
        if (kind == "recipe") url += "&q=" + Uri.EscapeDataString(title);
        await page.GotoAsync(url);
        var panel = Panel(page);
        await Expect(panel).ToBeVisibleAsync();
        await panel.Locator("label.row", new() { HasText = title }).First.ClickAsync();
        if (servings is not null) await panel.Locator("#add-servings").FillAsync(servings);
        await panel.Locator($"button[name=mode][value={mode}]").ClickAsync();
        await page.WaitForURLAsync(u => new Uri(u).AbsolutePath == $"/mise/plan/{week}");
    }
    /// <summary>The week list's tile (or tiles: a vote tile too) for <paramref name="date"/> (yyyy-MM-dd).</summary>
    public static ILocator Tile(IPage page, string date) => page.Locator($".week-tiles .tile[data-date='{date}']");

    /// <summary>The day sheet or page, open.</summary>
    public static ILocator DayPanel(IPage page) => page.Locator("dialog[open]#day-panel");

    /// <summary>Removes the planned meal or option titled <paramref name="title"/> through the day page.</summary>
    public static async Task RemoveAsync(IPage page, string baseUrl, string date, string title)
    {
        await page.GotoAsync($"{baseUrl}/mise/plan/{WeekOf(date)}/day/{date}");
        var entry = DayPanel(page).Locator(".entry", new() { HasTextString = title });
        await entry.First.GetByRole(AriaRole.Button, new() { Name = "Remove" }).ClickAsync();
        await Expect(DayPanel(page)).ToHaveCountAsync(0); // htmx swapped the plan and closed it, or the post redirected
        await page.GotoAsync($"{baseUrl}/mise/plan/{WeekOf(date)}/day/{date}");
        await Expect(DayPanel(page).Locator(".entry", new() { HasTextString = title })).ToHaveCountAsync(0);
    }

    /// <summary>A screenshot when MISE_SHOTS names a folder; nothing otherwise.</summary>
    public static async Task ShotAsync(IPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, name + ".png") });
    }
}
