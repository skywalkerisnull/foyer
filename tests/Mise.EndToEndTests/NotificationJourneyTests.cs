using System.Buffers.Text;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>
/// The notifications page (/notifications, from More): what to be told about, saved as a plain form and under htmx; this phone's
/// state where the browser has no Push API (an iPhone before Mise is on the Home Screen); and a device signed up, tested,
/// turned off and removed through the page's forms. Plus "Who's cooking" on the day sheet. Pushes are recorded, never sent.
/// </summary>
[Collection(E2eCollection.Name)]
public class NotificationJourneyTests(E2eFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static int weekOffset;

    private static string FreshWednesday() =>
        new DateOnly(2081, 1, 1).AddDays(7 * Interlocked.Increment(ref weekOffset)).ToString("yyyy-MM-dd");

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonNode.Parse(text)!;
    }

    private static ILocator Kind(IPage page, string title) => page.Locator("#notification-choices label.li", new() { HasText = title }).Locator("input[type=checkbox]");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Each_kind_is_turned_off_and_on_and_the_thaw_lead_set(bool javaScript)
    {
        var user = $"nora{(javaScript ? "js" : "plain")}";
        var page = await fixture.SignInAsync(user, javaScript: javaScript, width: 390, height: 844);

        await page.GotoAsync($"{fixture.BaseUrl}/mise/more");
        await page.GetByRole(AriaRole.Link, new() { Name = "Notifications" }).ClickAsync();
        await page.WaitForURLAsync(u => new Uri(u).AbsolutePath == "/notifications");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Mise" })).ToBeVisibleAsync();
        await Expect(Kind(page, "Plan changes")).ToBeCheckedAsync();

        await Kind(page, "Plan changes").UncheckAsync();
        await page.Locator("select[name='days:mise.thaw']").SelectOptionAsync("2");
        var time = page.Locator("input[name='time:mise.thaw']");
        if (!javaScript)
        {
            await time.FillAsync("07:30");
            await page.Locator("#notification-choices").GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        }
        else
        {
            // Each change is sent by itself, so "Saved." may be the first one's.
            await page.RunAndWaitForResponseAsync(async () =>
            {
                await time.FillAsync("07:30");
                await time.BlurAsync();
            }, r => r.Ok && Uri.UnescapeDataString(r.Request.PostData ?? "").Contains("07:30"));
        }

        await Expect(page.Locator("main").GetByText("Saved.")).ToBeVisibleAsync();

        await page.ReloadAsync();
        await Expect(Kind(page, "Plan changes")).Not.ToBeCheckedAsync();
        await Expect(Kind(page, "Time to start cooking")).ToBeCheckedAsync();
        await Expect(page.Locator("select[name='days:mise.thaw']")).ToHaveValueAsync("2");
        await Expect(page.Locator("input[name='time:mise.thaw']")).ToHaveValueAsync("07:30");

        if (javaScript)
        {
            // Under htmx a switch saves the moment it's flipped, no Save needed.
            await Kind(page, "Plan changes").CheckAsync();
            await Expect(page.Locator("#notification-choices")).ToContainTextAsync("Saved.");
            await page.ReloadAsync();
            await Expect(Kind(page, "Plan changes")).ToBeCheckedAsync();
        }
        else
        {
            // Turning notifications on needs JavaScript: the button stays hidden and the page says so.
            await Expect(page.Locator("[data-push-subscribe]")).ToBeHiddenAsync();
        }
    }

    [Fact]
    public async Task Without_the_Push_API_the_page_says_to_add_Mise_to_the_Home_Screen()
    {
        var page = await fixture.SignInAsync("isla", width: 390, height: 844);
        // As Safari on an iPhone before Mise is on the Home Screen: no PushManager.
        await page.Context.AddInitScriptAsync("delete window.PushManager;");

        await page.GotoAsync($"{fixture.BaseUrl}/notifications");

        var card = page.Locator("#push-here");
        await Expect(card.Locator("[data-push-unsupported]")).ToBeVisibleAsync();
        await Expect(card.Locator("[data-push-unsupported]")).ToContainTextAsync("Add to Home Screen");
        await Expect(card.Locator("[data-push-status]")).ToContainTextAsync("can’t get notifications");
        await Expect(card.Locator("[data-push-subscribe]")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task Where_the_browser_can_the_page_offers_to_turn_them_on()
    {
        var page = await fixture.SignInAsync("theo", width: 390, height: 844);

        // A browser with nobody at it blocks them, and then the page says what to do about that instead.
        await page.AddInitScriptAsync("Object.defineProperty(Notification, 'permission', { get: () => 'default' })");
        await page.GotoAsync($"{fixture.BaseUrl}/notifications");

        var card = page.Locator("#push-here");
        await Expect(card.Locator("[data-push-subscribe]")).ToBeVisibleAsync();
        await Expect(card.Locator("[data-push-subscribe]")).ToHaveTextAsync("Turn on notifications on this phone");
        await Expect(card.Locator("[data-push-unsupported]")).ToBeHiddenAsync();
        var key = await card.GetAttributeAsync("data-key");
        Assert.Equal(65, Base64Url.DecodeFromChars(key!).Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_device_signed_up_gets_a_test_and_is_turned_off_and_removed(bool javaScript)
    {
        var user = $"remy{(javaScript ? "js" : "plain")}";
        var page = await fixture.SignInAsync(user, javaScript: javaScript, width: 390, height: 844);
        await page.GotoAsync($"{fixture.BaseUrl}/notifications");
        var endpoint = $"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}";

        // What notifications.js posts once the phone says yes (the remote browser can't subscribe for real).
        var form = page.Locator("form[data-push-form]");
        foreach (var (name, value) in new[]
        {
            ("endpoint", endpoint),
            ("p256dh", Base64Url.EncodeToString([0x04, .. RandomNumberGenerator.GetBytes(64)])),
            ("auth", Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16))),
        })
        {
            await form.Locator($"input[name={name}]").EvaluateAsync("(el, v) => el.value = v", value);
        }

        await form.EvaluateAsync("f => f.submit()");
        await Expect(page.Locator("main")).ToContainTextAsync("Notifications are on for this phone.");
        var device = page.Locator($".push-device[data-endpoint='{endpoint}']");
        await Expect(device).ToContainTextAsync("fcm.googleapis.com");

        await page.GetByRole(AriaRole.Button, new() { Name = "Send a test" }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Sent to 1 device");
        Assert.Contains(fixture.Pushes.Sent, s => s.Endpoint == endpoint && s.Payload.Title == "Foyer notifications are on");

        await device.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex("^Turn off") }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Turned off for that device.");
        await Expect(device).ToContainTextAsync("turned off");
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Send a test" })).ToHaveCountAsync(0);

        await device.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex("^Remove") }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("won't get notifications any more");
        await Expect(page.Locator($".push-device[data-endpoint='{endpoint}']")).ToHaveCountAsync(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Who_is_cooking_is_set_on_the_day_sheet(bool javaScript)
    {
        var date = FreshWednesday();
        var week = PlanUi.WeekOf(date);
        var title = $"Curry {Guid.NewGuid().ToString("N")[..6]}";
        using (var api = await fixture.ApiClientAsync("parent"))
        {
            var recipe = await ReadAsync(await api.PostAsJsonAsync("mise/v1/recipes", new
            {
                title, servings = 4, ingredients = new object[] { new { name = "chicken", quantity = 1.0, unit = "kg" } }, steps = new[] { "Cook it." },
            }, Ct));
            await ReadAsync(await api.PostAsJsonAsync("mise/v1/meal-entries",
                new { date, slot = "MEAL_SLOT_DINNER", recipeId = recipe["id"]!.GetValue<string>(), servings = 4 }, Ct));
        }

        var page = await fixture.SignInAsync("aubrey", javaScript: javaScript, width: 390, height: 844);
        await page.GotoAsync($"{fixture.BaseUrl}/mise/plan/{week}/day/{date}");
        var meal = PlanUi.DayPanel(page).Locator(".entry.planned", new() { HasText = title });
        var cooks = meal.Locator("details.meal-cooks");
        await Expect(cooks.Locator("summary")).ToHaveTextAsync("Who's cooking?");
        await cooks.Locator("summary").ClickAsync();
        // Aubrey ticks their own name.
        await cooks.Locator("label.check-label", new() { HasText = "Aubrey" }).First.ClickAsync();
        await cooks.GetByRole(AriaRole.Button, new() { Name = $"Save who's cooking {title}" }).ClickAsync();

        await Expect(PlanUi.DayPanel(page)).ToHaveCountAsync(0);
        await page.WaitForURLAsync(u => new Uri(u).AbsolutePath == $"/mise/plan/{week}");
        await page.GotoAsync($"{fixture.BaseUrl}/mise/plan/{week}/day/{date}");
        meal = PlanUi.DayPanel(page).Locator(".entry.planned", new() { HasText = title });
        await Expect(meal.Locator(".meal-cooks__summary")).ToContainTextAsync(new System.Text.RegularExpressions.Regex("Cooking: aubrey", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }
}
