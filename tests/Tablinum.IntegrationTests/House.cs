using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Foyer.Tests;

[assembly: AssemblyFixture(typeof(Services))]

namespace Tablinum.IntegrationTests;

/// <summary>A made-up house, through the API as an app would.</summary>
internal static class House
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static readonly byte[] Pdf = "%PDF-1.4 a made-up manual"u8.ToArray();
    public static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    [ModuleInitializer]
    internal static void Register() => Arrangement.More = [new TablinumModule()];

    public static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane")).DateTime);
    public static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string In(int days) => Iso(Today.AddDays(days));

    public static Task<Arrangement> StartAsync(Services services, bool split) => Arrangement.StartAsync(services, split, ["tablinum"]);

    public static async Task<JsonElement> GetItAsync(this HttpClient api, string path, int status = 200) => await ReadAsync(await api.GetAsync("/tablinum/v1/" + path, Ct), status);
    public static async Task<JsonElement> PostItAsync(this HttpClient api, string path, object body, int status = 200) => await ReadAsync(await api.PostAsJsonAsync("/tablinum/v1/" + path, body, Ct), status);
    public static async Task<JsonElement> PutItAsync(this HttpClient api, string path, object body, int status = 200) => await ReadAsync(await api.PutAsJsonAsync("/tablinum/v1/" + path, body, Ct), status);
    public static async Task<JsonElement> DeleteItAsync(this HttpClient api, string path, int status = 200) => await ReadAsync(await api.DeleteAsync("/tablinum/v1/" + path, Ct), status);

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage answer, int status)
    {
        using (answer)
        {
            var text = await answer.Content.ReadAsStringAsync(Ct);
            Assert.True((int)answer.StatusCode == status, $"{answer.RequestMessage!.Method} {answer.RequestMessage.RequestUri}: {(int)answer.StatusCode} {text}");
            return text.StartsWith('{') ? JsonDocument.Parse(text).RootElement : default;
        }
    }

    public static string Say(this JsonElement of, string field) => of.TryGetProperty(field, out var value) ? value.ToString() : "";
    public static string Id(this JsonElement of) => of.Say("id");
    public static JsonElement[] All(this JsonElement of, string field) => of.TryGetProperty(field, out var value) ? [.. value.EnumerateArray()] : [];

    /// <summary>What's wrong with one field.</summary>
    public static string Wrong(this JsonElement refused, string field) =>
        refused.All("details").SelectMany(d => d.All("fieldViolations")).Where(v => v.Say("field") == field).Select(v => v.Say("description")).FirstOrDefault() ?? "";

    public static async Task<string> ThingAsync(this HttpClient api, string name = "Dishwasher", string? warranty = null) =>
        (await api.PostItAsync("things", new { name, place = "Kitchen", kind = "THING_KIND_APPLIANCE", make = "Brightwash", model = "BW-60", warrantyUntil = warranty ?? "" })).Id();

    public static async Task<JsonElement> JobAsync(this HttpClient api, string thing, string name = "Clean the filter", int due = 0, string person = "", object[]? uses = null, object? schedule = null) =>
        await api.PostItAsync("jobs", new { thingId = thing, name, schedule = schedule ?? new { every = new { count = 3, unit = "UNIT_MONTHS" } }, nextDue = In(due), personId = person, steps = new[] { "Turn it off.", "Rinse it." }, minutes = 10, uses = uses ?? [] });

    public static async Task<string> PaperAsync(this HttpClient api, string thing, string kind = "MANUAL", byte[]? content = null, string name = "") =>
        (await api.PostItAsync($"things/{thing}/papers", new { kind = "PAPER_KIND_" + kind, name, content = content ?? Pdf })).Id();

    /// <summary>Their id. Asking makes them somebody Foyer knows.</summary>
    public static async Task<string> MeAsync(this HttpClient api) => (await api.GetFromJsonAsync<JsonElement>("/v1/people/me/access", Ct)).Say("personId");

    /// <summary>A form as a browser without JavaScript sends it.</summary>
    public static async Task<HttpResponseMessage> SendFormAsync(this HttpClient browser, string page, string action, params (string Name, string Value)[] fields)
    {
        var html = await browser.GetStringAsync(page, Ct);
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        return await browser.PostAsync(action, new FormUrlEncodedContent([new("__RequestVerificationToken", token), .. fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))]), Ct);
    }

    /// <summary>One form of a page, filled in as the page has it, for whoever posts it: once, twice, or long after.</summary>
    public static async Task<PageForm> FormAsync(this HttpClient browser, string page, Func<IHtmlFormElement, bool>? which = null) =>
        await PageForm.ReadAsync(browser, page, await browser.GetAsync(page, Ct), which);

    /// <summary>What finishing a job sends: which time round it was when it was looked at.</summary>
    public static object Finish(JsonElement job, string? on = null) => new { round = job.Say("round"), doneOn = on ?? "" };

    public static void Is(this HttpResponseMessage answer, HttpStatusCode status) => Assert.Equal(status, answer.StatusCode);
}

/// <summary>A form on a page, and the page's words.</summary>
internal sealed class PageForm(HttpClient browser, string page, IHtmlDocument document, IHtmlFormElement form)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly Dictionary<string, string> typed = [];

    public string Words => document.Body!.TextContent;
    public string this[string name]
    {
        get => typed.GetValueOrDefault(name) ?? form.QuerySelector($"[name='{name}']") switch
        {
            IHtmlInputElement i => i.Value,
            IHtmlSelectElement s => s.Value ?? "",
            IHtmlTextAreaElement t => t.TextContent,
            _ => throw new InvalidOperationException($"No {name} on {page}."),
        };
        set => typed[name] = value;
    }

    public static async Task<PageForm> ReadAsync(HttpClient browser, string page, HttpResponseMessage answer, Func<IHtmlFormElement, bool>? which = null)
    {
        var text = await answer.Content.ReadAsStringAsync(Ct);
        Assert.True(answer.IsSuccessStatusCode, $"{page}: {(int)answer.StatusCode} {text}");
        var document = new HtmlParser().ParseDocument(text);
        // The page's own, not the shell's.
        var form = document.QuerySelectorAll(".tablinum form").OfType<IHtmlFormElement>().First(which ?? (_ => true));
        return new PageForm(browser, page, document, form);
    }

    public Task<HttpResponseMessage> PostAsync((string Name, byte[] Content)? file = null)
    {
        var fields = form.QuerySelectorAll("input[name],select[name],textarea[name]")
            .Where(e => e is not IHtmlInputElement { Type: "file" } && e is not IHtmlInputElement { Type: "radio" or "checkbox", IsChecked: false })
            .Select(e => e.GetAttribute("name")!).Distinct().Select(n => new KeyValuePair<string, string>(n, form.QuerySelector($"[name='{n}'][type=radio]") is null ? this[n] : form.QuerySelectorAll($"[name='{n}']").OfType<IHtmlInputElement>().First(r => r.IsChecked).Value));
        var to = form.GetAttribute("action") is { Length: > 0 } action ? action : page;
        if (file is not { } f) return browser.PostAsync(to, new FormUrlEncodedContent(fields), Ct);
        var many = new MultipartFormDataContent();
        foreach (var (name, value) in fields) many.Add(new StringContent(value), name);
        many.Add(new ByteArrayContent(f.Content), f.Name, "paper.pdf");
        return browser.PostAsync(to, many, Ct);
    }

    /// <summary>The same form again, as the answer has it.</summary>
    public async Task<PageForm> AgainAsync(HttpResponseMessage answer, string field) => await ReadAsync(browser, page, answer, f => f.QuerySelector($"[name='{field}']") is not null);
}
