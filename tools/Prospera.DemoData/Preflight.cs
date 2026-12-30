using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Google.Protobuf;
using Prospera.Contracts.V1;

namespace Prospera.DemoData;

/// <summary>A server that may be written to: the person to act as, everyone there, the categories, and the server's date.</summary>
internal sealed record Ready(ProsperaApi Api, Person Me, IReadOnlyList<Person> People, IReadOnlyList<Category> Categories, DateOnly Today);

/// <summary>
/// Everything that must be true before the tool writes anything. Each check that fails is a <see cref="RefusedException"/>, and
/// there is no way past one. Only reads are sent from here.
/// </summary>
internal static class Preflight
{
    /// <summary>For any server: that it is a test one, and who the tool acts as there.</summary>
    /// <param name="provider">Reaches the sign-in's address. It must not follow redirects.</param>
    /// <param name="server">Reaches Prospera, with its address as the base. It must not follow redirects.</param>
    public static async Task<Ready> SignInAsync(Options options, HttpClient provider, HttpClient server, TextWriter output, CancellationToken ct)
    {
        RequireHttps("server", options.Server);
        RequireHttps("sign-in", options.Authority);
        await RequireMockAsync(options, provider, server, ct);

        var api = new ProsperaApi(server, await TokenAsync(options, provider, await DiscoverAsync(options, provider, ct), options.As, ct)
            ?? throw new RefusedException("The sign-in gave no token for that name."));
        var me = (await api.GetAsync<GetMeResponse>("/prospera/v1/me", ct)).Person
            ?? throw new RefusedException($"The sign-in \"{options.As}\" isn't linked to a person: sign in to Prospera in a browser once and choose who you are, then run this again.");
        output.WriteLine($"Prospera at {options.Server.AbsoluteUri.TrimEnd('/')}, as {me.DisplayName}.");

        var people = (await api.GetAsync<ListPeopleResponse>("/prospera/v1/people", ct)).People;
        var categories = (await api.GetAsync<ListCategoriesResponse>("/prospera/v1/categories?include_archived=true", ct)).Categories;
        var date = (await api.GetAsync<GetNetWorthResponse>("/prospera/v1/net-worth", ct)).Date;
        return new Ready(api, me, people, categories, HistoryStage.FromDate(date));
    }

    /// <summary>For an empty server, to load the household into.</summary>
    public static async Task<Ready> CheckAsync(Options options, HttpClient provider, HttpClient server, TextWriter output, CancellationToken ct)
    {
        var ready = await SignInAsync(options, provider, server, output, ct);
        if ((await ready.Api.GetAsync<ListAccountsResponse>("/prospera/v1/accounts?include_closed=true", ct)).Accounts.Count > 0)
        {
            throw new RefusedException("This Prospera already has accounts, so nothing was added: the invented household needs an empty one.");
        }

        if (ready.People.Count > 2) throw new RefusedException($"This Prospera has {ready.People.Count} people, and the invented household is two.");

        if (options.Today > ready.Today) throw new RefusedException("--today is after the server's own date, and it refuses anything in the future.");

        var archived = ready.Categories.FirstOrDefault(c => c.Archived && HistoryStage.CategoriesUsed.Any(d => Matches(c, d)));
        if (archived is not null) throw new RefusedException($"The category \"{archived.Name}\" is archived, and the invented household uses it: restore it first.");

        RequireYes(options);
        return ready;
    }

    /// <summary>Writing to a server elsewhere takes a second look at its address and the person, which have been printed.</summary>
    public static void RequireYes(Options options)
    {
        if (!Options.IsLocal(options.Server) && !options.Yes) throw new RefusedException("That server isn't on this machine. If it is the right one, run this again with --yes.");
    }

    public static bool Matches(Category category, DemoCategory wanted) => category.Kind == wanted.Kind
        && string.Equals(category.Group, wanted.Group, StringComparison.OrdinalIgnoreCase) && string.Equals(category.Name, wanted.Name, StringComparison.OrdinalIgnoreCase);

    private static void RequireHttps(string what, Uri address)
    {
        if (address.Scheme != Uri.UriSchemeHttps && !Options.IsLocal(address)) throw new RefusedException($"The {what}'s address must start with https, because it isn't on this machine.");
    }

    /// <summary>
    /// Proof that the sign-in is the mock one: it gives a token to a client nobody has registered, under a name and a secret made
    /// up this moment, which no real provider does. And that this server trusts it: a server with a real sign-in refuses the token.
    /// </summary>
    private static async Task RequireMockAsync(Options options, HttpClient provider, HttpClient server, CancellationToken ct)
    {
        var endpoint = await DiscoverAsync(options, provider, ct);
        var token = await TokenAsync(options, provider, endpoint, $"demo-check-{Guid.NewGuid():N}", ct)
            ?? throw new RefusedException("That sign-in refused a client it doesn't know, so it isn't the mock one, and this tool only works with the mock one.");

        using var request = new HttpRequestMessage(HttpMethod.Get, "/prospera/v1/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await SendAsync(server, request, options.Server, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        // In Foyer, Prospera isn't there for anyone who hasn't been let in, and a stranger hasn't.
        if (response.StatusCode == HttpStatusCode.NotFound && await FoyerTrustsAsync(token, options, server, ct)) return;
        if (!response.IsSuccessStatusCode)
        {
            throw new RefusedException($"That server didn't accept the mock sign-in's token (it answered {(int)response.StatusCode}), so it may hold real data.");
        }

        try
        {
            // An error page or another program could answer 200 to anything.
            if (JsonParser.Default.Parse<GetMeResponse>(text).Person is not null) throw new RefusedException("That server says a made-up sign-in is somebody, so it isn't checking who signs in.");
        }
        catch (Exception ex) when (ex is InvalidProtocolBufferException or InvalidJsonException)
        {
            throw new RefusedException("What answered at that server's address isn't Prospera's API.");
        }
    }

    /// <summary>Whether Foyer itself takes the made-up sign-in's token, and answers nobody without one or with nonsense for one.</summary>
    private static async Task<bool> FoyerTrustsAsync(string token, Options options, HttpClient server, CancellationToken ct)
    {
        async Task<HttpStatusCode> AskAsync(string? bearer)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/people");
            if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            using var response = await SendAsync(server, request, options.Server, ct);
            return response.StatusCode;
        }

        return await AskAsync(token) == HttpStatusCode.OK
            && await AskAsync(null) == HttpStatusCode.Unauthorized
            // Something in front of it that lets any token through would pass the first two.
            && await AskAsync($"nonsense-{Guid.NewGuid():N}") == HttpStatusCode.Unauthorized;
    }

    /// <summary>The token endpoint, from the provider's own description of itself.</summary>
    private static async Task<Uri> DiscoverAsync(Options options, HttpClient provider, CancellationToken ct)
    {
        var authority = options.Authority.AbsoluteUri.TrimEnd('/');
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{authority}/.well-known/openid-configuration");
        using var response = await SendAsync(provider, request, options.Authority, ct);
        if (!response.IsSuccessStatusCode) throw new RefusedException($"There is no sign-in at {authority}: it answered {(int)response.StatusCode}.");
        var description = Json(await response.Content.ReadAsStringAsync(ct));
        if (Text(description, "issuer") != authority) throw new RefusedException("The sign-in's description names another issuer than the address given.");
        if (!Uri.TryCreate(Text(description, "token_endpoint"), UriKind.Absolute, out var endpoint)
            || Uri.Compare(endpoint, options.Authority, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) != 0)
        {
            throw new RefusedException("The sign-in's token address isn't at the address given.");
        }

        return endpoint;
    }

    /// <summary>A token for a client name, which the mock provider makes the sign-in's name; null when it refuses.</summary>
    private static async Task<string?> TokenAsync(Options options, HttpClient provider, Uri endpoint, string name, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = name,
                ["client_secret"] = Guid.NewGuid().ToString("N"),
                ["scope"] = "openid person",
            }),
        };
        using var response = await SendAsync(provider, request, options.Authority, ct);
        return response.IsSuccessStatusCode && Text(Json(await response.Content.ReadAsStringAsync(ct)), "access_token") is { Length: > 0 } token ? token : null;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpRequestMessage request, Uri address, CancellationToken ct)
    {
        try
        {
            return await http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new RefusedException($"{address.GetLeftPart(UriPartial.Authority)} couldn't be reached: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RefusedException($"{address.GetLeftPart(UriPartial.Authority)} took too long to answer.");
        }
    }

    private static JsonElement Json(string text)
    {
        try
        {
            using var json = JsonDocument.Parse(text);
            return json.RootElement.Clone();
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static string? Text(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
