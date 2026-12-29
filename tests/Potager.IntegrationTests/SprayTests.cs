using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Npgsql;
using Potager.Contracts.Garden.V1;

namespace Potager.IntegrationTests;

/// <summary>When the weather looks suitable for spraying, and what the family sprays.</summary>
public sealed partial class SprayTests(Services services)
{
    private const string Outlook = "/potager/v1/spray-outlook", Products = "/potager/v1/spray-products", Label = "The label decides";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")] private static partial Regex Token();

    /// <summary>A home whose every hour is the same, and fine for spraying by day unless changed.</summary>
    private async Task<(Arrangement Foyer, HttpClient Api)> StartAsync(Action<WeatherSource>? weather = null, bool place = true)
    {
        var foyer = await Garden.StartAsync(services, false, ["potager"]);
        (foyer.Weather.Rain, foyer.Weather.Gust) = (0, 15);
        weather?.Invoke(foyer.Weather);
        var api = await foyer.ApiAsync("parent");
        if (!place) return (foyer, api);
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow", climate = "CLIMATE_WARM_TEMPERATE" }, Ct)).EnsureSuccessStatusCode();
        for (var i = 0; i < 150 && ((string?)(await api.ReadAsync(Outlook))["weatherAsOf"] ?? "").Length == 0; i++) await Task.Delay(100, Ct);
        return (foyer, api);
    }

    [Fact]
    public async Task A_product_has_no_amount_anywhere()
    {
        var (foyer, _) = await StartAsync(place: false);
        await using var _1 = foyer;
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var ask = data.CreateCommand("SELECT column_name FROM information_schema.columns WHERE table_schema = 'potager' AND table_name LIKE 'spray%'");
        await using var rows = await ask.ExecuteReaderAsync(Ct);
        var names = SprayReflection.Descriptor.MessageTypes.SelectMany(m => m.Fields.InDeclarationOrder()).Select(f => f.Name).ToList();
        while (await rows.ReadAsync(Ct)) names.Add(rows.GetString(0));
        Assert.Contains("bee_warning", names);
        Assert.DoesNotContain(names, n => Regex.IsMatch(n, "dose|rate|mix|amount|quantity|dilut|litre|_ml|gram", RegexOptions.IgnoreCase));
    }

    [Fact]
    public async Task Only_those_let_change_what_we_spray()
    {
        var (foyer, api) = await StartAsync();
        await using var _1 = foyer;
        using var child = await foyer.ApiAsync("child");
        var oil = await api.AddAsync(Products, new { name = "Shed oil", usedFor = "Scale" });
        var one = $"{Products}/{(string)oil["id"]!}";
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync(Products, new { name = "Other" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PutAsJsonAsync(one, oil, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.DeleteAsync(one, Ct)).StatusCode);

        // Anyone in the garden sees the list and the outlook, and no buttons they haven't.
        Assert.Single((await child.ReadAsync(Products)).All("products"));
        Assert.NotEmpty((await child.ReadAsync(Outlook)).All("next"));
        using var robin = await foyer.SignInAsync("child-robin");
        var page = await robin.GetStringAsync("/potager/spray", Ct);
        Assert.Contains("Shed oil", page, StringComparison.Ordinal);
        Assert.DoesNotContain("/potager/spray/products/", page, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await robin.GetAsync("/potager/spray/products/new", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_outlook_says_looks_suitable_and_the_label_decides()
    {
        var (foyer, api) = await StartAsync();
        await using var _1 = foyer;
        var any = await api.ReadAsync(Outlook);
        Assert.StartsWith(Label, (string)any["label"]!, StringComparison.Ordinal);
        Assert.InRange(any.All("next").Count, 2, 3);
        Assert.All(any.All("next"), w => Assert.Equal("The weather looks suitable. The label decides: read it every time.", (string)w!["says"]!));
        Assert.Contains("Open-Meteo", (string)any["credit"]!, StringComparison.Ordinal);
        // Whose every number is: a source's, our own, or some of each.
        Assert.All(any.All("rules"), r => Assert.True(((string?)r!["source"] ?? "").Length + ((string?)r["ours"] ?? "").Length > 0));
        Assert.Contains(any.All("rules"), r => ((string)r!["says"]!).StartsWith("Gusts", StringComparison.Ordinal) && ((string)r["ours"]!).StartsWith("Our own number", StringComparison.Ordinal) && ((string?)r["source"] ?? "").Length == 0);

        // Bees are about in every hour there is here, so what harms them is never plainly suitable.
        var spray = await api.AddAsync(Products, new { name = "Shed spray", beeWarning = true });
        var bees = await api.ReadAsync($"{Outlook}?product_id={(string)spray["id"]!}");
        Assert.All(bees.All("next"), w => Assert.Equal("The weather looks suitable, but bees are about by day: do as the label says.", (string)w!["says"]!));
        Assert.Contains("bees", (string)bees["bees"]!, StringComparison.Ordinal);
        if ((string)bees["now"]! == "SUITS_YES") Assert.Contains("bees are about by day", (string)bees["says"]!, StringComparison.Ordinal);

        using var alex = await foyer.SignInAsync("alex");
        var page = WebUtility.HtmlDecode(await alex.GetStringAsync("/potager/spray?for=" + (string)spray["id"]!, Ct));
        Assert.Contains("but bees are about by day", page, StringComparison.Ordinal);
        // Once: in the heading of a yes, and under any other answer. When the yes has lapsed it's said there.
        var answer = Regex.Match(page, "(?s)id=\"outlook\".*?</section>").Value;
        var lapsed = Regex.Match(answer, "(?s)<div class=\"lapsed\".*?</div>").Value;
        Assert.NotEmpty(lapsed);
        var stands = answer.Replace(lapsed, "", StringComparison.Ordinal);
        Assert.Single(Regex.Matches(stands, "about by day"));
        Assert.Equal(stands.Contains("The weather looks suitable until", StringComparison.Ordinal), lapsed.Contains("warns about bees", StringComparison.Ordinal));
        Assert.Contains("How this is worked out", page, StringComparison.Ordinal);
        Assert.Contains("Cold isn't judged", page, StringComparison.Ordinal);
        Assert.Matches(@"Worked out at \d+:\d\d [ap]m on \w+day \d+ \w+\.", page);
        Assert.Contains("Check its label for how long it needs without rain.", page, StringComparison.Ordinal);
        Assert.Matches("(?s)id=\"outlook\".*?" + Label + ".*?</section>", page);
        // Asked of nothing in particular, it says whose label warns.
        Assert.StartsWith("The label of Shed spray warns about bees", (string)(await api.ReadAsync(Outlook))["bees"]!, StringComparison.Ordinal);
        Assert.Contains("The label of Shed spray warns about bees", WebUtility.HtmlDecode(await alex.GetStringAsync("/potager/spray", Ct)), StringComparison.Ordinal);
        // One that's gone gets no answer, and not the one for anything.
        (await api.DeleteAsync($"{Products}/{(string)spray["id"]!}", Ct)).EnsureSuccessStatusCode();
        var gone = WebUtility.HtmlDecode(await alex.GetStringAsync("/potager/spray?for=" + (string)spray["id"]!, Ct));
        Assert.Contains("That's no longer in what you spray", gone, StringComparison.Ordinal);
        Assert.DoesNotContain("The weather", gone, StringComparison.Ordinal);
    }

    [Fact, Setting("home.clock")]
    public async Task On_the_24_hour_clock_every_time_is()
    {
        var (foyer, api) = await StartAsync();
        await using var _1 = foyer;
        Assert.All((await api.ReadAsync(Outlook)).All("next"), w => Assert.Matches(" [ap]m|noon", (string)w!["when"]!));
        (await api.PutAsJsonAsync("/v1/settings/home.clock", new { value = "24" }, Ct)).EnsureSuccessStatusCode();
        Assert.All((await api.ReadAsync(Outlook)).All("next"), w => Assert.Matches(@", \d\d:\d\d to \d\d:\d\d$", (string)w!["when"]!));
        using var alex = await foyer.SignInAsync("alex");
        var page = WebUtility.HtmlDecode(await alex.GetStringAsync("/potager/spray", Ct));
        Assert.Matches(@"Worked out at \d\d:\d\d on ", page);
        Assert.DoesNotMatch(@"\d [ap]m\b", page);

        // The diary's too.
        var oil = await api.AddAsync(Products, new { name = "Shed oil" });
        await api.AddAsync("/potager/v1/sprays", new { spray = new { productId = (string)oil["id"]!, bedIds = new[] { await api.BedAsync() } }, labelDoesntSay = true });
        page = WebUtility.HtmlDecode(await alex.GetStringAsync("/potager/spray", Ct));
        Assert.Contains("Shed oil", page, StringComparison.Ordinal);
        Assert.Matches(@"(Today|Yesterday|today|yesterday), [A-Z][a-z]+day, \d\d:\d\d\b", page);
        Assert.DoesNotMatch(@"\d [ap]m\b", page);
    }

    [Fact]
    public async Task A_windy_week_says_what_stood_in_the_way()
    {
        var (foyer, api) = await StartAsync(w => w.Wind = 28);
        await using var _1 = foyer;
        var outlook = await api.ReadAsync(Outlook);
        Assert.Equal(("SUITS_NO", "None in the next three days. Mostly too windy.", 0), ((string)outlook["now"]!, (string)outlook["none"]!, outlook.All("next").Count));
        Assert.NotEmpty(outlook.All("reasons"));
        Assert.False((bool?)outlook["needsWeather"] ?? false);
        using var alex = await foyer.SignInAsync("alex");
        Assert.Matches("(?s)id=\"next\".*?Mostly too windy.*?" + Label + ".*?</section>", await alex.GetStringAsync("/potager/spray", Ct));
    }

    [Fact]
    public async Task What_the_forecast_lacks_is_named_and_leads_to_choosing_another()
    {
        var (foyer, api) = await StartAsync(w => w.Humidity = null);
        await using var _1 = foyer;
        var outlook = await api.ReadAsync(Outlook);
        Assert.Equal(("Can't say when next: the forecast doesn't give humidity.", true, 0), ((string)outlook["none"]!, (bool)outlook["needsWeather"]!, outlook.All("next").Count));
        Assert.NotEqual("SUITS_YES", (string)outlook["now"]!);
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("href=\"/weather/place\"", await alex.GetStringAsync("/potager/spray", Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_place_it_cant_say_and_an_adult_is_led_to_choose_one()
    {
        var (foyer, api) = await StartAsync(place: false);
        await using var _1 = foyer;
        var outlook = await api.ReadAsync(Outlook);
        Assert.Equal(("SUITS_CANT_SAY", true), ((string)outlook["now"]!, (bool)outlook["needsWeather"]!));
        Assert.StartsWith(Label, (string)outlook["label"]!, StringComparison.Ordinal);
        using var alex = await foyer.SignInAsync("alex");
        using var robin = await foyer.SignInAsync("child-robin");
        Assert.Contains("href=\"/weather/place\"", await alex.GetStringAsync("/potager/spray", Ct), StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/weather/place\"", await robin.GetStringAsync("/potager/spray", Ct), StringComparison.Ordinal);
    }

    /// <summary>Either is enough: a source can give its days and not its hours.</summary>
    [Theory]
    [InlineData("last_ok_at")]
    [InlineData("hours_at")]
    public async Task Old_weather_cant_say(string which)
    {
        var (foyer, api) = await StartAsync();
        await using var _1 = foyer;
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using (var age = data.CreateCommand($"UPDATE home.weather_place SET {which} = now() - interval '7 hours'")) Assert.Equal(1, await age.ExecuteNonQueryAsync(Ct));
        var outlook = await api.ReadAsync(Outlook);
        Assert.Equal(("SUITS_CANT_SAY", 0), ((string)outlook["now"]!, outlook.All("next").Count));
        Assert.Contains("7 hours ago", (string)outlook["says"]!, StringComparison.Ordinal);
    }

    [Fact, Setting("potager.spray_wind"), Setting("potager.spray_gust"), Setting("potager.spray_rain_free")]
    public async Task A_home_chooses_its_own_wind_gusts_and_hours()
    {
        var (foyer, api) = await StartAsync(w => (w.Wind, w.Gust) = (12, 25));
        await using var _1 = foyer;
        async Task<JsonNode> ChooseAsync(string setting, int value, Func<JsonNode, bool> seen)
        {
            (await api.PutAsJsonAsync("/v1/settings/potager." + setting, new { value = value.ToString(System.Globalization.CultureInfo.InvariantCulture) }, Ct)).EnsureSuccessStatusCode();
            var outlook = await api.ReadAsync(Outlook);
            for (var i = 0; i < 100 && !seen(outlook); i++) { await Task.Delay(100, Ct); outlook = await api.ReadAsync(Outlook); }
            Assert.True(seen(outlook), $"{setting}: {outlook}");
            return outlook;
        }

        Assert.Equal("None in the next three days. Mostly too gusty.", (string)(await api.ReadAsync(Outlook))["none"]!);
        await ChooseAsync("spray_gust", 30, o => o.All("next").Count > 0);
        await ChooseAsync("spray_wind", 10, o => (string?)o["none"] == "None in the next three days. Mostly too windy.");
        await ChooseAsync("spray_rain_free", 6, o => o.All("rules").Any(r => (string)r!["says"]! == "No rain in that hour or the 6 after it."));
        // The label's own hours come first.
        var product = await api.AddAsync(Products, new { name = "Shed oil", rainFreeHours = 12 });
        Assert.Contains((await api.ReadAsync($"{Outlook}?product_id={(string)product["id"]!}")).All("rules"), r => (string)r!["says"]! == "No rain in that hour or the 12 after it.");
    }

    [Fact]
    public async Task A_label_not_above_rules_out_hot_days()
    {
        var (foyer, api) = await StartAsync();
        await using var _1 = foyer;
        var product = await api.AddAsync(Products, new { name = "Shed oil", maxC = 20 });
        Assert.Equal("None in the next three days. Mostly too hot a day for the label.", (string)(await api.ReadAsync($"{Outlook}?product_id={(string)product["id"]!}"))["none"]!);
    }

    [Fact]
    public async Task What_we_spray_is_checked_and_an_old_page_is_refused()
    {
        var (foyer, api) = await StartAsync(place: false);
        await using var _1 = foyer;
        Assert.Equal(["name", "rain_free_hours", "max_c"], await (await api.PostAsJsonAsync(Products, new { rainFreeHours = 73, maxC = 9 }, Ct)).RefusedAsync());
        var oil = await api.AddAsync(Products, new { name = " Shed  oil " });
        Assert.Equal("Shed oil", (string)oil["name"]!);
        Assert.Equal(["name"], await (await api.PostAsJsonAsync(Products, new { name = "shed OIL" }, Ct)).RefusedAsync());
        var one = $"{Products}/{(string)oil["id"]!}";
        var old = oil.DeepClone();
        oil["note"] = "Top shelf";
        (await api.PutAsJsonAsync(one, oil, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(["revision"], await (await api.PutAsJsonAsync(one, old, Ct)).RefusedAsync());
        Assert.Equal("Top shelf", (string)(await api.ReadAsync(Products)).All("products").Single()!["note"]!);
        // None is a figure, and isn't the same as nobody having said.
        Assert.Null((await api.ReadAsync(Products)).All("products").Single()!["withholdingDays"]);
        Assert.Equal(["withholding_days", "reapply_days"], await (await api.PostAsJsonAsync(Products, new { name = "Other", withholdingDays = 366, reapplyDays = 366 }, Ct)).RefusedAsync());
        Assert.Equal(0, (int?)(await api.AddAsync(Products, new { name = "Soap", withholdingDays = 0 }))["withholdingDays"]);
        (await api.DeleteAsync(one, Ct)).EnsureSuccessStatusCode();
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound), ((await api.DeleteAsync(one, Ct)).StatusCode, (await api.PutAsJsonAsync(one, old, Ct)).StatusCode, (await api.GetAsync($"{Outlook}?product_id={(string)oil["id"]!}", Ct)).StatusCode));
    }

    [Fact]
    public async Task What_we_spray_is_added_by_a_plain_form()
    {
        var (foyer, api) = await StartAsync(place: false);
        await using var _1 = foyer;
        using var alex = await foyer.SignInAsync("alex");
        const string New = "/potager/spray/products/new";
        async Task<HttpResponseMessage> SendAsync(string rain) => await alex.PostAsync(New, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token().Match(await alex.GetStringAsync(New, Ct)).Groups[1].Value, ["_handler"] = "product", ["Form.Name"] = "Shed oil", ["Form.Rain"] = rain, ["Form.Bees"] = "true",
        }), Ct);
        // What isn't a number is said, never taken as "the label doesn't say".
        using (var refused = await SendAsync("a day")) Assert.Contains("Between 1 and 72", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Empty((await api.ReadAsync(Products)).All("products"));
        using var sent = await SendAsync("24");
        Assert.Equal((HttpStatusCode.Redirect, "/potager/spray"), (sent.StatusCode, sent.Headers.Location!.IsAbsoluteUri ? sent.Headers.Location.AbsolutePath : sent.Headers.Location.ToString()));
        var saved = (await api.ReadAsync(Products)).All("products").Single()!;
        Assert.Equal(("Shed oil", 24, true), ((string)saved["name"]!, (int)saved["rainFreeHours"]!, (bool)saved["beeWarning"]!));
    }
}
