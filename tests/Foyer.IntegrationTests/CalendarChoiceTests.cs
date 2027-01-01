using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Foyer.Tests;

/// <summary>Why one of someone's own says only "Busy", where connecting one lands, and what a calendar starts as (ADR-0010).</summary>
public sealed class CalendarChoiceTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateOnly Sunday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(14 - (int)DateTime.UtcNow.DayOfWeek);
    private static string Day(int after) => Sunday.AddDays(after).ToString("yyyy-MM-dd");

    private static void Fill(Outside outside)
    {
        outside.Google.Add(("/events?", $$$"""{"items":[{"summary":"Swimming","start":{"date":"{{{Day(0)}}}"},"end":{"date":"{{{Day(1)}}}"}},{"summary":"Surprise","visibility":"private","start":{"date":"{{{Day(1)}}}"},"end":{"date":"{{{Day(2)}}}"}}]}"""));
        outside.Graph.Add(("calendarView", $$$"""{"value":[{"subject":"Surprise","sensitivity":"private","showAs":"busy","start":{"dateTime":"{{{Day(2)}}}T02:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"{{{Day(2)}}}T03:00:00.0000000","timeZone":"UTC"}}]}"""));
        outside.Graph.Add(("me/calendars?", """{"value":[{"id":"main=","name":"Work","isDefaultCalendar":true}]}"""));
        outside.Calendars["/club.ics"] = (HttpStatusCode.OK, $"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:test\r\nBEGIN:VEVENT\r\nUID:1\r\nSUMMARY:Surprise\r\nCLASS:PRIVATE\r\nDTSTART;VALUE=DATE:{Sunday.AddDays(3):yyyyMMdd}\r\nDTEND;VALUE=DATE:{Sunday.AddDays(4):yyyyMMdd}\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n");
    }

    private static async Task<string> ConnectAsync(HttpClient browser, string service)
    {
        if (service == "microsoft-365") return (await browser.GetAsync(await ConnectionTests.AgreeAsync(browser), Ct)).Headers.Location!.OriginalString;
        var sent = await ConnectionTests.PostAsync(browser, "/connections/google");
        var state = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(sent.Headers.Location!.Query)["state"].ToString();
        return (await browser.GetAsync($"/connections/google/callback?code=made-up&state={Uri.EscapeDataString(state)}", Ct)).Headers.Location!.OriginalString;
    }

    /// <summary>The calendars' own, a line for each: its day, and why it says only "Busy".</summary>
    private static async Task<List<string>> WhyAsync(HttpClient http) => [.. (await http.GetFromJsonAsync<JsonElement>($"/v1/calendar?first_day={Day(0)}&last_day={Day(6)}", Ct)).GetProperty("entries").EnumerateArray()
        .Where(e => !e.TryGetProperty("part", out var p) || p.GetString() is "")
        .Select(e => $"{DateOnly.Parse(e.GetProperty("firstDay").GetString()!).DayNumber - Sunday.DayNumber}:{Text(e, "title")}:{Text(e, "hidden").Replace("CALENDAR_HIDDEN_", "").Replace("UNSPECIFIED", "")}:{Text(e, "privateIn")}")];

    private static string Text(JsonElement from, string name) => from.TryGetProperty(name, out var value) ? value.GetString()! : "";

    [Fact]
    public async Task Only_its_owner_is_told_why_and_connecting_lands_on_the_choice()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, Arrangement.WithGoogle);
        Fill(foyer.Outside);
        var alex = await foyer.SignInAsync("alex");
        using var child = await foyer.ApiAsync("child");
        foreach (var service in new[] { "google", "microsoft-365" })
        {
            var to = await ConnectAsync(alex, service);
            Assert.Equal($"/calendar/calendars?done=connected&which={service}", to);
            var landed = await alex.GetStringAsync(to, Ct);
            Assert.Contains("is connected. Choose what the family sees", landed);
            Assert.Matches("<select[^>]*autofocus", landed);
        }

        var made = await alex.PostAsync("/calendar/add", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = System.Text.RegularExpressions.Regex.Match(await alex.GetStringAsync("/calendar/calendars", Ct), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value,
            ["address"] = "https://calendars.example/club.ics", ["name"] = "Club", ["sharing"] = "3",
        }), Ct);
        Assert.Contains("added=", made.Headers.Location!.OriginalString);

        // Busy by choice from both services; private in the one shared in full.
        var page = await alex.GetStringAsync("/calendar?view=list&day=" + Day(0), Ct);
        Assert.Contains("Only you can change this", page);
        Assert.Contains("Marked private in its calendar", page);
        Assert.DoesNotContain("Swimming", page);
        // Someone else is told nothing of why.
        Assert.All(await WhyAsync(child), w => Assert.EndsWith("::", w));
        Assert.DoesNotContain("Only you can change this", await (await foyer.SignInAsync("child-robin")).GetStringAsync("/calendar?view=list&day=" + Day(0), Ct));
    }

    private static string ChoiceOf(string page, string calendar)
    {
        var id = System.Text.RegularExpressions.Regex.Match(page, $"id=\"c-([^\"]+)\">{calendar}<").Groups[1].Value;
        return System.Text.RegularExpressions.Regex.Match(page, $"<select id=\"v-{id}\".*?</select>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
    }

    [Fact, Setting("home.calendar_sharing")]
    public async Task What_a_new_calendar_starts_as_changes_none_already_there()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, Arrangement.WithGoogle);
        Fill(foyer.Outside);
        var alex = await foyer.SignInAsync("alex");
        await ConnectAsync(alex, "microsoft-365");
        await alex.GetStringAsync("/calendar/calendars", Ct);
        var chosen = await ConnectionTests.PostAsync(alex, "/settings/yours", ("id", "home.calendar_sharing"), ("value", "everything"));
        Assert.Equal(HttpStatusCode.Redirect, chosen.StatusCode);
        await Arrangement.SettleAsync();
        await ConnectAsync(alex, "google");
        var page = await alex.GetStringAsync("/calendar/calendars", Ct);
        // The one just connected starts as chosen; the one that was there stays as it was.
        Assert.Matches("<option value=\"3\" selected[^>]*>", ChoiceOf(page, "Calendar"));
        Assert.Matches("<option value=\"2\" selected[^>]*>", ChoiceOf(page, "Work"));
    }
}
