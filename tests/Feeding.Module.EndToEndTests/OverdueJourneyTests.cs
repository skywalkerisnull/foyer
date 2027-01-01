using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

/// <summary>The time since the last feed turning amber and then red, on a page that's left open.</summary>
public class OverdueJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, InlineData(390, false), InlineData(390, true), InlineData(1440, false), InlineData(1440, true)]
    public async Task Left_open_it_turns_amber_and_then_red(int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago(2) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var page = visit.Page;
        var look = $"{width}-{(dark ? "dark" : "light")}";
        await page.Clock.InstallAsync();
        await page.GotoAsync(app.Address + "feeding/today");
        var tile = page.Locator("#today .nows .long");
        // Over other pages there's the line at the top, and no tile. Today has no line.
        async Task StandsAsync(string? band, string name)
        {
            if (band is null) await Expect(tile).Not.ToHaveAttributeAsync("data-band", new System.Text.RegularExpressions.Regex(".*"));
            else await Expect(tile).ToHaveAttributeAsync("data-band", band);
            var words = page.Locator("#today .nows .nt:has(.long) .band span");
            await Expect(words).ToHaveTextAsync(band is null ? "" : band == "amber" ? "Over 3h" : "Over 4h");
            // The colour is the band's own, and ink till there's one.
            var (drawn, expected) = (await tile.EvaluateAsync<string>("e => getComputedStyle(e).color"),
                await tile.EvaluateAsync<string>("(e, name) => { const probe = e.appendChild(document.createElement('i')); probe.style.color = `var(--${name})`; const is = getComputedStyle(probe).color; probe.remove(); return is; }", band ?? "ink"));
            Assert.Equal(expected, drawn);
            await visit.LooksRightAsync($"overdue-{name}-{look}");
        }

        await StandsAsync(null, "fine");
        await page.Clock.FastForwardAsync("01:05:00");
        await StandsAsync("amber", "amber");
        await page.Clock.FastForwardAsync("01:00:00");
        await StandsAsync("red", "red");
    }

    [Theory, InlineData(320), InlineData(390), InlineData(1440)]
    public async Task The_line_over_the_pages_says_it_too(int width)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, Time = Rest.Ago(5) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, false);
        await visit.Page.GotoAsync(app.Address + "feeding/timeline");
        await Expect(visit.Page.Locator("#live-round .long")).ToHaveAttributeAsync("data-band", "red");
        await Expect(visit.Page.Locator("#live-round .band span")).ToHaveTextAsync("Over 4h");
        await visit.LooksRightAsync($"overdue-line-{width}");
        await visit.Page.GotoAsync(app.Address + "");
        await Expect(visit.Page.Locator("section.fd .long")).ToHaveAttributeAsync("data-band", "red");
        await visit.LooksRightAsync($"overdue-home-{width}");
    }
}
