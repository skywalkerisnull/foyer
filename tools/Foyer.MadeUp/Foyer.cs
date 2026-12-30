using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prospera.DemoData;

namespace Foyer.MadeUp;

/// <summary>A Foyer on this machine with the mock sign-in, asked as one of the household. Anything else is refused.</summary>
internal sealed class Household(Uri server, Uri provider)
{
    private static readonly JsonSerializerOptions Plain = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly Dictionary<string, HttpClient> people = [];

    public Uri Server => server;
    public Uri Provider => provider;

    /// <summary>
    /// That it's safe to write to: on this machine, signing in with a provider that gives a token to a program nobody has registered, as no real one does, and empty.
    /// </summary>
    public async Task CheckAsync()
    {
        if (!server.IsLoopback || !provider.IsLoopback) throw new RefusedException("Only a Foyer on this machine can be filled with made-up records.");
        // The parts are ready a little after the rest.
        for (var i = 0; ; i++)
        {
            try
            {
                using var http = new HttpClient { BaseAddress = server };
                if ((await http.GetAsync("health/ready")).IsSuccessStatusCode) break;
            }
            catch (HttpRequestException) when (i < 60) { }

            if (i == 60) throw new RefusedException($"There's no Foyer at {server}.");
            await Task.Delay(1000);
        }

        await SignInAsync("Alex");
        if ((await GetAsync("Alex", "v1/people"))["people"]!.AsArray().Count > 1 || (await GetAsync("Alex", "mise/v1/recipes"))["recipes"] is JsonArray { Count: > 0 })
        {
            throw new RefusedException("This Foyer has something in it already, so nothing was added.");
        }
    }

    /// <summary>Signs in as a browser does, which is what makes someone one of the household.</summary>
    public async Task SignInAsync(string name)
    {
        using var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = server };
        browser.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        var challenge = await browser.GetAsync("");
        if (challenge.Headers.Location is not { IsAbsoluteUri: true } there || there.Authority != provider.Authority) throw new RefusedException($"Foyer at {server} doesn't sign in at {provider}.");
        using var asked = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var answer = await asked.PostAsync(there, new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = name }));
        // .NET's own jar keeps a Secure cookie from http, though a browser gives it to localhost.
        using var back = new HttpRequestMessage(HttpMethod.Get, answer.Headers.Location);
        back.Headers.Add("Cookie", string.Join("; ", challenge.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
        var signedIn = await browser.SendAsync(back);
        if (signedIn.StatusCode != HttpStatusCode.Redirect) throw new RefusedException($"{name} couldn't sign in: {(int)signedIn.StatusCode}.");
    }

    private async Task<HttpClient> AsAsync(string name)
    {
        if (people.TryGetValue(name, out var known)) return known;
        using var http = new HttpClient();
        var answer = await http.PostAsync(provider.AbsoluteUri.TrimEnd('/') + "/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = name, ["client_secret"] = "made-up", ["scope"] = "openid person",
        }));
        if (!answer.IsSuccessStatusCode) throw new RefusedException("That sign-in refused a program it doesn't know, so it isn't the mock one.");
        var token = (await answer.Content.ReadFromJsonAsync<JsonNode>())!["access_token"]!.GetValue<string>();
        return people[name] = new() { BaseAddress = server, Timeout = TimeSpan.FromMinutes(2), DefaultRequestHeaders = { Authorization = new AuthenticationHeaderValue("Bearer", token) } };
    }

    public Task<JsonNode> GetAsync(string who, string path) => SendAsync(who, HttpMethod.Get, path, null);
    public Task<JsonNode> PostAsync(string who, string path, object? body = null) => SendAsync(who, HttpMethod.Post, path, body ?? new { });
    public Task<JsonNode> PutAsync(string who, string path, object body) => SendAsync(who, HttpMethod.Put, path, body);
    public Task<JsonNode> PatchAsync(string who, string path, object body) => SendAsync(who, HttpMethod.Patch, path, body);

    private async Task<JsonNode> SendAsync(string who, HttpMethod method, string path, object? body)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body, options: Plain) };
        using var answer = await (await AsAsync(who)).SendAsync(request);
        var said = await answer.Content.ReadAsStringAsync();
        return answer.IsSuccessStatusCode ? JsonNode.Parse(said) ?? new JsonObject() : throw new RefusedException($"{method} {path} as {who}: {(int)answer.StatusCode} {said}\n{JsonSerializer.Serialize(body, Plain)}");
    }
}

/// <summary>Days and times by the home's clock, counted from now.</summary>
internal sealed class When(TimeProvider clock)
{
    private static readonly TimeZoneInfo Home = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");

    public DateTimeOffset Now => TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Home);
    public DateOnly Today { get; } = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Home).DateTime);

    /// <summary>A day so many from today, as the API writes one.</summary>
    public string Day(int from = 0) => Of(Today.AddDays(from));
    public static string Of(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public DateTimeOffset At(int day, string time)
    {
        var local = Today.AddDays(day).ToDateTime(TimeOnly.Parse(time, System.Globalization.CultureInfo.InvariantCulture));
        return new(local, Home.GetUtcOffset(local));
    }

    public static string Moment(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
    public string Said(int day, string time) => Moment(At(day, time));
    public bool HasBeen(int day, string time) => At(day, time) <= Now;
}
