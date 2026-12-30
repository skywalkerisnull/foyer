using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>"500 g flour (4 cups)" and "Whisk in the {flour}": both amounts follow the servings from the editor to the stove (ADR-0010).</summary>
[Collection(E2eCollection.Name)]
public class SecondMeasureJourneyTests(E2eFixture fixture)
{
    private const string Lines = "500 g bread flour (approx. 4 cups), sifted\n1.5 g dry yeast (½ tsp)\n2 cloves garlic\n1 cup milk\nsalt";

    private static async Task ShotAsync(IPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("MISE_SHOTS") is not { Length: > 0 } shots) return;
        await page.SetViewportSizeAsync(390, name.StartsWith("step", StringComparison.Ordinal) ? 844 : 2000); // the page scrolls inside the shell
        foreach (var scheme in new[] { ColorScheme.Light, ColorScheme.Dark })
        {
            await page.EmulateMediaAsync(new() { ColorScheme = scheme });
            await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"measures-{name}-{scheme.ToString().ToLowerInvariant()}.png") });
        }

        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
        await page.SetViewportSizeAsync(390, 844);
    }

    /// <summary>Writes a loaf, putting the yeast in a step from the editor's list. Returns its address.</summary>
    private async Task<string> WriteAsync(IPage page, bool javaScript)
    {
        var title = $"Garlic loaf {Guid.NewGuid().ToString("N")[..6]}";
        await page.GotoAsync(fixture.BaseUrl + "/mise/recipes/new");
        await page.FillAsync("#title", title);
        await page.FillAsync("#servings", "2");
        await Expect(page.Locator("#step-amounts")).ToContainTextAsync("Write the ingredients first");
        await StepsUi.FillAsync(page, "Whisk {bread flour} with {milk}.", "Stir in the yeast and salt.", "Fold in {garlic} and bake.");
        await page.FillAsync("#ingredients", Lines);
        if (javaScript) await page.Locator("#ingredients").BlurAsync();
        else await page.ClickAsync("#step-amounts-show");
        // Salt has no amount to put in.
        await Expect(page.Locator("#amount-of option")).ToHaveTextAsync(["Choose one", "bread flour", "dry yeast", "garlic", "milk"]);
        if (javaScript) await Expect(page.Locator("#ingredient-preview tbody tr").First).ToContainTextAsync("4 cups");

        await page.SelectOptionAsync("#amount-of", "dry yeast");
        await page.SelectOptionAsync("#amount-step", "2");
        await page.ClickAsync("#step-amounts-add");
        await Expect(page.Locator("#step-2")).ToHaveValueAsync("Stir in the {yeast} and salt.");
        await Expect(page.Locator("#title")).ToHaveValueAsync(title);
        await Expect(page.Locator("#amount-step")).ToHaveValueAsync("2");
        await ShotAsync(page, "editor" + (javaScript ? "" : "-nojs"));

        await page.ClickAsync("button:has-text('Save recipe')");
        await Expect(page.Locator("h1")).ToHaveTextAsync(title);
        return page.Url.Split('?', '#')[0];
    }

    private static ILocator Qty(IPage page, string name) => page.Locator("#ingredients li.ing", new() { HasText = name }).Locator(".ing__qty");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Both_amounts_follow_the_servings_on_the_recipe_the_start_sheet_and_the_stove(bool javaScript)
    {
        var page = await fixture.SignInAsync($"aubrey-measures-{(javaScript ? "js" : "nojs")}", javaScript, 390, 844);
        var recipe = await WriteAsync(page, javaScript);

        if (javaScript)
        {
            await page.FillAsync("#servings", "4");
            await page.Locator("#servings").DispatchEventAsync("change");
        }
        else
        {
            await page.GotoAsync(recipe + "?servings=4");
        }

        await Expect(Qty(page, "dry yeast")).ToHaveTextAsync("3 g · 1 tsp");
        await Expect(Qty(page, "bread flour")).ToHaveTextAsync("1 kg · 8 cups");
        await Expect(Qty(page, "garlic")).ToHaveTextAsync("4 cloves");
        var method = page.Locator("#method");
        await Expect(method).ToContainTextAsync("Whisk 1 kg (8 cups) bread flour with 2 cups milk.");
        await Expect(method).ToContainTextAsync("Stir in the 3 g (1 tsp) yeast and salt.");
        await Expect(method).ToHaveCountAsync(1);
        await Expect(page.Locator("body")).Not.ToContainTextAsync("{");
        await ShotAsync(page, "recipe" + (javaScript ? "" : "-nojs"));

        await page.GotoAsync(recipe + "/prep?when=now&servings=4");
        await Expect(page.Locator(".start-needs .ing", new() { HasText = "dry yeast" }).Locator(".ing__qty")).ToHaveTextAsync("3 g · 1 tsp");
        await Expect(page.Locator("body")).Not.ToContainTextAsync("{");
        await ShotAsync(page, "start" + (javaScript ? "" : "-nojs"));

        await page.GotoAsync(recipe + "/prep?when=now&servings=4&start=1");
        await page.Locator(".start-confirm").GetByRole(AriaRole.Button, new() { Name = "Start cooking" }).ClickAsync();
        await page.WaitForURLAsync("**/cook/sessions/**");
        var session = page.Url.Split('?')[0];
        await page.GotoAsync(session + "?step=2");
        await Expect(page.Locator(".step__text").First).ToHaveTextAsync("Stir in the 3 g (1 tsp) yeast and salt.");
        await Expect(page.Locator("#cook-live")).ToContainTextAsync("3 g · 1 tsp");
        await ShotAsync(page, "step" + (javaScript ? "" : "-nojs"));
        foreach (var view in new[] { "/ingredients", "/steps", "/timeline" })
        {
            await page.GotoAsync(session + view);
            await Expect(page.Locator("body")).ToContainTextAsync(view == "/ingredients" ? "1 kg · 8 cups" : "3 g (1 tsp) yeast");
            await Expect(page.Locator("body")).Not.ToContainTextAsync("{");
            await ShotAsync(page, view[1..] + (javaScript ? "" : "-nojs"));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Saved_unchanged_it_is_the_same_and_a_step_naming_nothing_is_explained(bool javaScript)
    {
        var page = await fixture.SignInAsync($"aubrey-measures-edit-{(javaScript ? "js" : "nojs")}", javaScript, 390, 844);
        var recipe = await WriteAsync(page, javaScript);

        for (var i = 0; i < 2; i++)
        {
            await page.GotoAsync(recipe + "/edit");
            await Expect(page.Locator("textarea#ingredients")).ToHaveValueAsync(Lines);
            await Expect(page.Locator("#step-2")).ToHaveValueAsync("Stir in the {yeast} and salt.");
            await page.ClickAsync("button:has-text('Save recipe')");
            await Expect(page.Locator("#ingredients")).ToBeVisibleAsync();
            await page.GotoAsync(recipe + "?servings=2"); // whoever else lives here by now
            await Expect(Qty(page, "dry yeast")).ToHaveTextAsync("1½ g · ½ tsp");
        }

        // The yeast is taken out while a step still says how much of it: said, and nothing typed is lost.
        await page.GotoAsync(recipe + "/edit");
        await page.FillAsync("#ingredients", Lines.Replace("1.5 g dry yeast (½ tsp)\n", "", StringComparison.Ordinal));
        await page.ClickAsync("button:has-text('Save recipe')");
        await Expect(page.Locator("#steps-editor .alert--error")).ToContainTextAsync("Step 2: “{yeast}” isn't one of the ingredients.");
        await Expect(page.Locator("#step-2")).ToHaveValueAsync("Stir in the {yeast} and salt.");
        await ShotAsync(page, "refused" + (javaScript ? "" : "-nojs"));
    }
}
