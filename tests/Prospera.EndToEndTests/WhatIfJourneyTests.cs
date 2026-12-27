using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;

namespace Prospera.EndToEndTests;

/// <summary>From two questions to an answer for both together. The figures are the API's, whatever the forecast's rules make them.</summary>
public sealed partial class WhatIfJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Two_what_ifs_are_compared_apart_and_together(bool phone, bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.AddPayAsync();
        await scene.EnterLoanAsync(new() { RepaymentType = RepaymentType.PrincipalAndInterest });
        var page = await scene.SignInAsync(javaScript, phone);
        var main = page.GetByRole(AriaRole.Main);
        // Each form is in a panel, which without scripts is a page.
        var form = page.Locator("#panel");

        // Each question fills in its own form: half a point more is what it suggests.
        await StartAsync("Interest rates change", "Rates rise 0.5");
        await Assertions.Expect(form.GetByLabel("How far, in percentage points")).ToHaveValueAsync("0.5");
        await form.GetByRole(AriaRole.Button, new() { Name = "See where it leads" }).ClickAsync();
        var rates = await ArrivedAsync("Rates rise 0.5");

        await StartAsync("Pay the mortgage faster", "Pay $500 more a month");
        var now = Money().Match(await form.GetByText("is repaid").InnerTextAsync()).Value;
        var more = decimal.Parse(now, CultureInfo.InvariantCulture) + 500;
        await form.GetByLabel("Repay each time").FillAsync(more.ToString(CultureInfo.InvariantCulture));
        await form.GetByRole(AriaRole.Button, new() { Name = "See where it leads" }).ClickAsync();
        var faster = await ArrivedAsync("Pay $500 more a month");

        // Apart, then together too, in the order they are listed.
        await page.GetByRole(AriaRole.Link, new() { Name = "Compare with other what-ifs" }).ClickAsync();
        await main.GetByRole(AriaRole.Checkbox, new() { Name = "Rates rise 0.5" }).CheckAsync();
        await Assertions.Expect(main.GetByRole(AriaRole.Checkbox, new() { Name = "Pay $500 more a month" })).ToBeCheckedAsync();
        await main.GetByRole(AriaRole.Button, new() { Name = "Compare", Exact = true }).ClickAsync();
        await AgreesAsync([faster], [rates]);
        await main.GetByRole(AriaRole.Checkbox, new() { Name = "Together" }).CheckAsync();
        await main.GetByRole(AriaRole.Button, new() { Name = "Compare", Exact = true }).ClickAsync();
        await AgreesAsync([faster], [rates], [faster, rates]);

        // A copy has the same changes, so the same answer.
        await page.GotoAsync($"{scene.Host.BaseUrl}/prospera/whatif/{faster}");
        // The words folded away, which say nothing of the name.
        var answer = await page.Locator(More + " > div").TextContentAsync();
        await main.GetByRole(AriaRole.Button, new() { Name = "Make a copy" }).ClickAsync();
        await ArrivedAsync("Copy of Pay $500 more a month", from: faster);
        Assert.Equal(answer, await page.Locator(More + " > div").TextContentAsync());
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/whatif");
        await Assertions.Expect(page.Locator(".compare a")).ToHaveCountAsync(3);

        // Unticking everything compares nothing, unlike opening the page.
        foreach (var box in await page.Locator(".compare input").AllAsync()) await box.UncheckAsync();
        await main.GetByRole(AriaRole.Button, new() { Name = "Compare", Exact = true }).ClickAsync();
        await Assertions.Expect(main.GetByText("Tick a what-if and press Compare")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(More)).ToHaveCountAsync(0);

        async Task StartAsync(string question, string name)
        {
            await page.GotoAsync(scene.Host.BaseUrl + "/prospera/whatif");
            if (await page.Locator(".compare").CountAsync() > 0) await page.OpenPanelAsync("New what-if", javaScript);
            await page.Locator("main a, #over a").Filter(new() { HasText = question }).Locator("visible=true").First.ClickAsync();
            await form.GetByLabel("What to call this what-if").FillAsync(name);
        }

        async Task<string> ArrivedAsync(string name, string from = "new")
        {
            await page.WaitForURLAsync(url => new Uri(url).AbsolutePath.StartsWith("/prospera/whatif/", StringComparison.Ordinal) && !new Uri(url).AbsolutePath.EndsWith(from, StringComparison.Ordinal));
            await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync(name);
            await Assertions.Expect(page.Locator("section[aria-label='What it comes to']")).ToBeVisibleAsync();
            return new Uri(page.Url).Segments[^1];
        }

        // What is said in words, the comparison above it and the API are of one mind, for each thing compared.
        async Task AgreesAsync(params string[][] compared)
        {
            var said = page.Locator(More);
            await Assertions.Expect(said).ToHaveCountAsync(compared.Length);
            var api = await scene.Api.CallAsync<CompareScenariosResponse>(HttpMethod.Post, "/prospera/v1/scenarios:compare",
                new CompareScenariosRequest { Combinations = { compared.Select(ids => new Combination { ScenarioIds = { ids } }) } });
            var rows = page.Locator("details:has(> #against) > table > tbody > tr");
            await Assertions.Expect(rows.Nth(0)).ToContainTextAsync(Dollars(api.Baseline.Summary.EndNetWorthCents));
            foreach (var (at, result) in api.Combinations.Index())
            {
                var (words, row, sum) = (said.Nth(at), rows.Nth(at + 1), result.Summary);
                await Assertions.Expect(words.Locator("summary")).ToHaveTextAsync("More about " + (await row.Locator("th .key").TextContentAsync())!.Trim());
                var difference = sum.NetWorthDifferenceCents;
                Assert.NotEqual(0, difference);
                Assert.Equal(difference, sum.EndNetWorthCents - api.Baseline.Summary.EndNetWorthCents);
                await Assertions.Expect(words).ToContainTextAsync($"{Dollars(Math.Abs(difference))} {(difference > 0 ? "better" : "worse")} off.");
                await Assertions.Expect(words).ToContainTextAsync($"The least cash you'd have is {Dollars(sum.LowestCashCents)}, on ");
                await Assertions.Expect(words).ToContainTextAsync($"Net worth would be {Dollars(sum.EndNetWorthCents)}, and interest charged {Dollars(sum.InterestChargedCents)}.");
                await Assertions.Expect(row.Locator("td[data-label^=\"Net worth, \"]")).ToContainTextAsync($"{(difference > 0 ? "Up" : "Down")} {Dollars(Math.Abs(difference))}");
                await Assertions.Expect(row.Locator("td[data-label=\"Least cash\"]")).ToContainTextAsync(Dollars(sum.LowestCashCents));
                await Assertions.Expect(row.Locator("td[data-label=\"To spend or save\"]")).ToContainTextAsync((await words.Locator("strong").TextContentAsync())!.Replace(" to spend or save", "", StringComparison.Ordinal));

                // The words have the month in full, the table in short.
                var free = DateOnly.ParseExact((await row.Locator("td[data-label=Loan-free]").TextContentAsync())!.Trim(), "MMM yyyy", CultureInfo.InvariantCulture);
                await Assertions.Expect(words).ToContainTextAsync($"You'd be loan-free in {free.ToString("MMMM yyyy", CultureInfo.InvariantCulture)}");
            }
        }
    }

    /// <summary>All that is said of one what-if, inside the figures' fold.</summary>
    private const string More = "details.fold details.fold";

    private static string Dollars(long cents) => (cents < 0 ? "\u2212" : "") + Math.Round(Math.Abs(cents) / 100m, MidpointRounding.AwayFromZero).ToString("$#,0", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"[\d,]+\.\d\d")]
    private static partial Regex Money();
}
