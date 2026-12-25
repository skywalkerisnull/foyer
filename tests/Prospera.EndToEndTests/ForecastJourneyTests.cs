using Microsoft.Playwright;

namespace Prospera.EndToEndTests;

/// <summary>From a rough forecast to a better one, by following what it asks for.</summary>
public sealed class ForecastJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Each_detail_asked_for_changes_the_forecast(bool phone, bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.AddPayAsync();
        var page = await scene.SignInAsync(javaScript, phone);
        if (phone) await page.Locator(".nav-more > summary").ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Forecast", Exact = true }).Locator("visible=true").ClickAsync();
        var worth = page.Locator(".safe-figure").First;
        var rough = await worth.InnerTextAsync();
        var next = page.Locator("#next");
        await Assertions.Expect(page.GetByText("No interest is shown for Home loan")).ToBeVisibleAsync();

        // The loan comes first. Its form is open, and saving comes back for the next detail.
        await Assertions.Expect(next.Locator("h3").First).ToHaveTextAsync("Home loan");
        await next.GetByRole(AriaRole.Link, new() { Name = "Add its rate and term" }).ClickAsync();
        var loan = page.Locator("#forecast form").First;
        await loan.GetByLabel("Interest rate now").FillAsync("5.84%");
        await loan.GetByLabel("Must be paid off by").FillAsync("2050-06-30");
        await loan.GetByLabel("Next repayment").FillAsync("2027-01-01");
        await loan.GetByLabel("Repaid from").SelectOptionAsync(new SelectOptionValue { Label = "Everyday" });
        await loan.GetByRole(AriaRole.Button, new() { Name = "Save details" }).ClickAsync();
        await page.WaitForURLAsync(scene.Host.BaseUrl + "/forecast#next");
        await Assertions.Expect(worth).Not.ToHaveTextAsync(rough);
        var withLoan = await worth.InnerTextAsync();
        var debts = page.Locator("section[aria-labelledby=debts-ahead]");
        var owed = await debts.Locator(".money--debt").AllInnerTextsAsync();
        Assert.Equal("\u2212$300,000", owed[0]);
        Assert.True(string.CompareOrdinal(owed[1], owed[0]) < 0, $"Owed went from {owed[0]} to {owed[1]}.");

        // Then the pay.
        await Assertions.Expect(next.Locator("h3").First).ToHaveTextAsync("Employer Pay");
        await next.GetByRole(AriaRole.Link, new() { Name = "Add pay details" }).ClickAsync();
        var pay = page.Locator("#pay form").First;
        await pay.GetByLabel("Pay before tax, a year").FillAsync("104,000");
        await pay.GetByRole(AriaRole.Button, new() { Name = "Save pay details" }).ClickAsync();
        await page.WaitForURLAsync(scene.Host.BaseUrl + "/forecast#next");
        await Assertions.Expect(worth).Not.ToHaveTextAsync(withLoan);
        await Assertions.Expect(page.Locator("#tax").GetByText("Tax year 2026\u201327")).ToBeVisibleAsync();

        // The events behind a figure add up to it.
        var interest = debts.GetByRole(AriaRole.Link, new() { Name = "of interest" });
        var figure = (await interest.InnerTextAsync()).Split(' ')[0];
        await interest.ClickAsync();
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Behind the forecast");
        var total = await page.Locator(".panel-head strong").InnerTextAsync();
        Assert.Equal(decimal.Parse(figure.TrimStart('$'), System.Globalization.CultureInfo.InvariantCulture),
            Math.Round(decimal.Parse(total.TrimStart('\u2212', '$'), System.Globalization.CultureInfo.InvariantCulture), MidpointRounding.AwayFromZero));
    }
}
