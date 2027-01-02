using System.Net.Http.Headers;
using Foyer.Host.Assistants;
using Foyer.Host.Calendar;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;

namespace Foyer.Host.Parts;

/// <summary>What one part answered. <paramref name="Answer"/> is null when it didn't, or not in time.</summary>
public sealed record FromPart<T>(ModuleInfo Part, T? Answer) where T : class;

/// <summary>
/// Asks every part someone can open for its share of a page: a card, what needs a look, what a search finds. Always over HTTP
/// and as them, from this container or another, so the part's own rules decide what they see. All at once, a
/// second at most, and one that fails takes only itself.
/// </summary>
public sealed class PartsGateway(HttpClient http, ModuleSet modules, PartsStore parts, ISettings settings, IConfiguration configuration, IHttpContextAccessor accessor, IAntiforgery antiforgery, IServiceProvider services, OwnCall own, ILogger<PartsGateway> log)
{
    public const string FormCookie = "__Host-foyer.af";
    private string firstPage = "";

    public Task<IReadOnlyList<FromPart<string>>> CardsAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        // A card's forms are for the cookie this page is about to set, if it's the first.
        if (accessor.HttpContext is { } context && antiforgery.GetAndStoreTokens(context).CookieToken is { } first) firstPage = $"; {FormCookie}={first}";
        return AskAsync(user, "_parts/card", async (r, c) => await r.Content.ReadAsStringAsync(c), ct);
    }

    public Task<IReadOnlyList<FromPart<List<AttentionItem>>>> AttentionAsync(ClaimsPrincipal user, CancellationToken ct, IReadOnlyCollection<string>? only = null) =>
        AskAsync(user, "_parts/attention", (r, c) => r.Content.ReadFromJsonAsync<List<AttentionItem>>(c), ct, only: Only(only));

    public Task<IReadOnlyList<FromPart<List<SearchHit>>>> SearchAsync(string words, ClaimsPrincipal user, CancellationToken ct, IReadOnlyCollection<string>? only = null) =>
        AskAsync(user, "_parts/search", (r, c) => r.Content.ReadFromJsonAsync<List<SearchHit>>(c), ct, new Words(words), Only(only));

    public Task<IReadOnlyList<FromPart<List<DatedItem>>>> DatesAsync(DateOnly first, DateOnly last, ClaimsPrincipal user, CancellationToken ct) =>
        AskAsync(user, DatesOf(first, last), (r, c) => r.Content.ReadFromJsonAsync<List<DatedItem>>(c), ct);

    /// <summary>The same as a person has chosen to see it on their calendar: a part they've turned off isn't asked, and what they've turned off of another is left out before it answers.</summary>
    internal Task<IReadOnlyList<FromPart<List<DatedItem>>>> CalendarAsync(DateOnly first, DateOnly last, ClaimsPrincipal user, CancellationToken ct) =>
        AskAsync(user, DatesOf(first, last), (r, c) => r.Content.ReadFromJsonAsync<List<DatedItem>>(c), ct, only: p => CalendarShown.Shows(p, settings, user),
            more: p => string.Concat(CalendarShown.Without(p, settings, user).Select(id => "&without=" + Uri.EscapeDataString(id))));

    /// <summary>What they've chosen on the parts' own pages of it, in words by the kind's setting. A part that doesn't answer has nothing to say.</summary>
    internal async Task<IReadOnlyDictionary<string, string>> ChosenOnCalendarAsync(ClaimsPrincipal user, CancellationToken ct) =>
        (await AskAsync(user, "_parts/dates/chosen", (r, c) => r.Content.ReadFromJsonAsync<Dictionary<string, string>>(c), ct, only: p => p.Calendar?.Kinds?.Any(k => k.Choose is not null) == true))
            .SelectMany(p => (p.Answer ?? []).Where(a => p.Part.Calendar!.Kinds!.Any(k => k.Shown.Id == a.Key))).ToDictionary(StringComparer.Ordinal);

    private static string DatesOf(DateOnly first, DateOnly last) => $"_parts/dates?first={first:yyyy-MM-dd}&last={last:yyyy-MM-dd}";

    /// <summary>What each part has to settle while Foyer is set up. Adults only.</summary>
    internal Task<IReadOnlyList<FromPart<List<SetupStep>>>> SetupAsync(ClaimsPrincipal user, CancellationToken ct) =>
        AskAsync(user, "_parts/setup", (r, c) => r.Content.ReadFromJsonAsync<List<SetupStep>>(c), ct);

    /// <summary>What each part has to say of a move (ADR-0027). Adults only. Null from one that moves nothing.</summary>
    internal Task<IReadOnlyList<FromPart<T>>> MovingAsync<T>(ClaimsPrincipal user, string what, CancellationToken ct, object? said = null, Func<ModuleInfo, bool>? only = null) where T : class =>
        AskAsync(user, "_parts/moving/" + what, (r, c) => r.Content.ReadFromJsonAsync<T>(c), ct, said, only);

    /// <summary>What each part looks after, of those with a setting that can be chosen for one; or of one part.</summary>
    internal Task<IReadOnlyList<FromPart<Subjects>>> SubjectsAsync(ClaimsPrincipal user, CancellationToken ct, string? part = null) =>
        AskAsync(user, "_parts/feature-subjects", (r, c) => r.Content.ReadFromJsonAsync<Subjects>(c), ct, only: p => modules.HasSubjects(p.Id) && (part is null || p.Id == part));

    /// <summary>The settings parts keep themselves, by id. One that isn't here couldn't be asked for.</summary>
    internal async Task<IReadOnlyDictionary<string, KeptByPart>> KeptAsync(ClaimsPrincipal user, IReadOnlyCollection<string> of, CancellationToken ct) => of.Count == 0 ? new Dictionary<string, KeptByPart>()
        : (await AskAsync(user, "_parts/settings", (r, c) => r.Content.ReadFromJsonAsync<List<KeptByPart>>(c), ct, only: Only(of))).SelectMany(p => p.Answer ?? []).ToDictionary(k => k.Id, StringComparer.Ordinal);

    /// <summary>What a part says a change would do. Nobody's answer when it's turned off.</summary>
    internal Task<IReadOnlyList<FromPart<Said>>> ChangesAsync(ClaimsPrincipal user, string part, ChangeAsked change, CancellationToken ct) =>
        AskAsync(user, "_parts/changes", (r, c) => r.Content.ReadFromJsonAsync<Said>(c), ct, change, p => p.Id == part);

    /// <param name="Of">Null when it has nothing to say.</param>
    internal sealed record Said(WhatChanges? Of);

    /// <summary>Goes on only if there's such a subject, as far as they may know.</summary>
    internal async Task SubjectAsync(ClaimsPrincipal user, string part, string subject, CancellationToken ct)
    {
        if ((await SubjectsAsync(user, ct, part)).FirstOrDefault()?.Answer is not { } all) throw Infrastructure.RpcErrors.FailedPrecondition($"{modules.Known.First(m => m.Id == part).Name} isn't running just now, or isn't open to you.");
        if (all.Of.All(s => s.Id != subject)) throw Infrastructure.RpcErrors.NotFound("Subject");
    }

    internal sealed record Subjects(string Noun, IReadOnlyList<FeatureSubject> Of);

    /// <summary>None named is all of them.</summary>
    private static Func<ModuleInfo, bool>? Only(IReadOnlyCollection<string>? parts) => parts is null or { Count: 0 } ? null : p => parts.Contains(p.Id);

    /// <summary>Posted, so what someone looks for is in no address and no log.</summary>
    internal sealed record Words(string? Q);

    private async Task<IReadOnlyList<FromPart<T>>> AskAsync<T>(ClaimsPrincipal user, string what, Func<HttpResponseMessage, CancellationToken, Task<T?>> read, CancellationToken ct, object? words = null, Func<ModuleInfo, bool>? only = null, Func<ModuleInfo, string>? more = null) where T : class
    {
        var asked = new List<Task<FromPart<T>>>();
        // For an assistant, only the parts it has been let look in.
        var grants = user.IsAssistant() ? await services.GetRequiredService<AssistantStore>().GrantsAsync(user, ct) : null;
        foreach (var part in modules.Known.Where(p => modules.IsInstalled(p.Id) && grants?.ContainsKey(p.Id) != false && only?.Invoke(p) != false))
        {
            switch (await parts.StateAsync(part.Id, user, ct: ct))
            {
                case PartState.Ready: asked.Add(AskOneAsync(part, what + more?.Invoke(part), read, words, ct)); break;
                case PartState.NotAnswering: asked.Add(Task.FromResult(new FromPart<T>(part, null))); break;
            }
        }

        return await Task.WhenAll(asked);
    }

    /// <summary>A browser's cookies as a part may have them: with the session and the forms' own, and its own of course, and without what Foyer's accounts keep for themselves. No part has any use for those.</summary>
    internal static string ForParts(string? header) => header is null || !header.Contains("__Host-foyer.", StringComparison.Ordinal) ? header ?? ""
        : string.Join("; ", header.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(c => !c.StartsWith("__Host-foyer.", StringComparison.Ordinal)
            || c.StartsWith(FormCookie + "=", StringComparison.Ordinal) || c.StartsWith(Auth.AuthSetup.SessionCookie, StringComparison.Ordinal)));

    private async Task<FromPart<T>> AskOneAsync<T>(ModuleInfo part, string what, Func<HttpResponseMessage, CancellationToken, Task<T?>> read, object? words, CancellationToken ct) where T : class
    {
        // Out here: having no home to ask for is a mistake of ours, and not a part that didn't answer.
        var ours = own.Word();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(settings.AnswerWithin());
        try
        {
            // Only ever to the addresses in our own settings: the session goes with it.
            using var request = new HttpRequestMessage(words is null ? HttpMethod.Get : HttpMethod.Post, new Uri(modules.Remote.GetValueOrDefault(part.Id) ?? configuration.SelfAddress(), $"/{part.Id}/{what}"));
            request.Headers.Add(OwnCall.Header, ours);
            if (words is not null) request.Content = JsonContent.Create(words);
            // A card is asked for as the browser would, with the session, so its forms work. The rest with the person's token, whether that
            // came from the session or from an app.
            if (what == "_parts/card")
            {
                if (ForParts(accessor.HttpContext?.Request.Headers.Cookie.ToString()) is { Length: > 0 } session) request.Headers.TryAddWithoutValidation("Cookie", session + firstPage);
            }
            else if (accessor.HttpContext is { } context && await AccessTokenHandler.TokenAsync(context) is { } token)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (context.User.IsAssistant() || context.Request.Headers.ContainsKey(AssistantCall.Header)) request.Headers.TryAddWithoutValidation(AssistantCall.Header, services.GetRequiredService<AssistantProof>().Make(token, part.Id, [what.Split('?')[0]]));
            }

            using var response = await http.SendAsync(request, limit.Token);
            response.EnsureSuccessStatusCode();
            return new FromPart<T>(part, await read(response, limit.Token));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "{Part} didn't answer for {What}.", part.Id, what);
            return new FromPart<T>(part, null);
        }
    }
}

/// <summary>The forms' cookie. Always marked for https, which its name needs, and a browser takes from localhost too: antiforgery itself refuses to work at all without https when told to mark it.</summary>
internal sealed class FormsCookie : CookieBuilder
{
    public FormsCookie() => (Name, Path, HttpOnly, SameSite, IsEssential, SecurePolicy) = (PartsGateway.FormCookie, "/", true, SameSiteMode.Strict, true, CookieSecurePolicy.SameAsRequest);

    public override CookieOptions Build(HttpContext context, DateTimeOffset expiresFrom)
    {
        var made = base.Build(context, expiresFrom);
        made.Secure = true;
        return made;
    }
}
