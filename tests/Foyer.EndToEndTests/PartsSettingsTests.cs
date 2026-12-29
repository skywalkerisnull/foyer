using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>The real parts' settings, and where Mise uses some of them, to look at. With FOYER_SHOTS set to a folder, the pictures are put there.</summary>
public class PartsSettingsTests(Services services, Browser browser)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_parts_settings_the_start_sheet_and_cook_mode_look_like_this()
    {
        if (Environment.GetEnvironmentVariable("FOYER_SHOTS") is not { Length: > 0 } folder) return;
        await using var foyer = await Arrangement.StartAsync(services, split: false, ["mise", "potager", "tablinum", "prospera", "feeding"],
            () => [new Mise.Server.MiseModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule(), new Prospera.Server.ProsperaModule(), new Feeding.Module.FeedingModule()], null, "--Foyer:RunBy=alex", "--Home:FirstIn=test-parent", "--Mise:Doneness=well_done", "--Mise:OvenHeats=35");
        using var api = await foyer.ApiAsync("parent");
        async Task<JsonElement> SaysAsync(HttpResponseMessage answer)
        {
            var text = await answer.Content.ReadAsStringAsync(Ct);
            Assert.True(answer.IsSuccessStatusCode, text);
            return JsonDocument.Parse(text).RootElement;
        }

        // Prospera starts closed. Its settings are only for whoever is in, and opened wider than it starts, it says so.
        var me = (await SaysAsync(await api.GetAsync("/v1/people/me/access", Ct))).GetProperty("personId").GetString();
        await SaysAsync(await api.PatchAsJsonAsync($"/v1/people/{me}/access", new { changes = new Dictionary<string, bool> { ["prospera"] = true } }, Ct));
        await SaysAsync(await api.PutAsJsonAsync("/v1/parts/prospera", new { letInOnly = false }, Ct));
        var guide = (await SaysAsync(await api.GetAsync("/mise/v1/roast-profiles", Ct))).GetProperty("profiles").EnumerateArray().First(p => p.GetProperty("name").GetString()!.StartsWith("Beef", StringComparison.Ordinal)).GetProperty("id").GetString();
        var recipe = (await SaysAsync(await api.PostAsJsonAsync("/mise/v1/recipes", new
        {
            title = "Roast beef", servings = 4, roastProfileId = guide, ingredients = new[] { new { name = "beef roast" }, new { name = "olive oil" } },
            steps = new[] { "Rub the beef with oil and salt.", "Roast it.", "Rest it, then slice." },
        }, Ct))).GetProperty("id").GetString();

        async Task<IPage> SignInAsync(int width, ColorScheme scheme)
        {
            var context = await browser.Chromium.NewContextAsync(new() { ColorScheme = scheme, ViewportSize = new() { Width = width, Height = 844 } });
            context.SetDefaultTimeout(10_000);
            var page = await context.NewPageAsync();
            await page.GotoAsync(foyer.Address.ToString());
            await page.Locator("input[name=username]").FillAsync("alex");
            await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
            await Expect(page.Locator("#me")).ToBeVisibleAsync();
            return page;
        }

        var heights = new List<string>();
        foreach (var (width, scheme) in new[] { (390, ColorScheme.Light), (390, ColorScheme.Dark), (1280, ColorScheme.Light), (1280, ColorScheme.Dark) })
        {
            var page = await SignInAsync(width, scheme);
            async Task PictureAsync(string name, ILocator? of = null)
            {
                await page.EvaluateAsync("document.fonts.ready");
                var path = $"{folder}/parts-{name}-{width}{scheme}.png";
                if (of is not null) await of.ScreenshotAsync(new() { Path = path });
                else await page.ScreenshotAsync(new() { Path = path });
            }

            foreach (var where in new[] { "settings", "settings/shared", "settings/apps", "settings/apps/mise", "settings/apps/potager", "settings/apps/tablinum", "settings/apps/prospera", "settings/apps/feeding", "running" })
            {
                await page.GotoAsync(foyer.Address + where);
                var tall = await TallAsync();
                heights.Add($"{where} at {width}: {tall}");
                await page.SetViewportSizeAsync(width, tall);
                await PictureAsync(where.Replace('/', '-'));
                if (await page.Locator("details.group").CountAsync() > 0)
                {
                    await page.EvaluateAsync("() => document.querySelectorAll('details.group').forEach(d => d.open = true)");
                    await page.SetViewportSizeAsync(width, await TallAsync());
                    await PictureAsync(where.Replace('/', '-') + "-open");
                }

                await page.SetViewportSizeAsync(width, 844);
            }

            Task<int> TallAsync() => page.EvaluateAsync<int>("() => { const m = document.querySelector('main'); return m.scrollHeight + innerHeight - m.clientHeight; }");

            await page.GotoAsync($"{foyer.Address}mise/recipes/{recipe}/prep?kg=2&when=now");
            await PictureAsync("start-sheet");
            var cook = (await SaysAsync(await api.PostAsJsonAsync("/mise/v1/cook-sessions", new { recipeId = recipe, weightGrams = 2000 }, Ct))).GetProperty("id").GetString();
            foreach (var at in new[] { "", "/steps", "/timeline" })
            {
                await page.GotoAsync($"{foyer.Address}mise/cook/sessions/{cook}{at}");
                await PictureAsync("cook" + at.Replace('/', '-'));
            }

            await page.Context.CloseAsync();
        }

        await File.WriteAllLinesAsync($"{folder}/heights.txt", heights, Ct);
    }
}
