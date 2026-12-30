using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Prospera.Server.Auth;

/// <summary>
/// Lets the question about a new rule, and nothing else, ask how many payments match (Prospera's ADR-0006). An assistant that got the number could guess at descriptions a letter at a time. Foyer asks the
/// question in the assistant's own request, so there is only its token to call with: this word goes beside it, for one text and that token, for half a minute. It is made with the keys Foyer's
/// containers share, in <c>CategoryTools.SaysAddRuleAsync</c> alone, and is never in an answer.
/// </summary>
public sealed class RuleQuestion(IDataProtectionProvider keys, TimeProvider clock)
{
    public const string Header = "X-Prospera-Rule-Question";
    private static readonly TimeSpan Lasts = TimeSpan.FromSeconds(30);
    private readonly IDataProtector protector = keys.CreateProtector("prospera.rule-question.v1");

    private sealed record Said(string Text, string Token, DateTimeOffset Until);

    public string Word(string text, string token) => protector.Protect(JsonSerializer.Serialize(new Said(Hash(text), Hash(token), clock.GetUtcNow() + Lasts)));

    /// <summary>Whether the request has a word made for its own token.</summary>
    public bool IsAsked(HttpContext http) => Read(http) is not null;

    /// <summary>Whether that word is for this text.</summary>
    public bool IsAbout(HttpContext http, string text) => Read(http) is { } said && said.Text == Hash(text);

    private Said? Read(HttpContext http)
    {
        if (http.Request.Headers[Header] is not [{ Length: > 0 and < 2000 } word] || http.Request.Headers.Authorization is not [{ Length: > 7 } sent] || !sent.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            return JsonSerializer.Deserialize<Said>(protector.Unprotect(word)) is { } said && said.Until >= clock.GetUtcNow() && said.Token == Hash(sent[7..].Trim()) ? said : null;
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return null;
        }
    }

    private static string Hash(string of) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(of)));
}

/// <summary>
/// How many payments a text had when an assistant's person was first asked about it. Foyer works its question out again before it does what was agreed to, and tells the assistant when it has
/// changed. With a new count each time, that would tell it that a payment with the text had come in. So the number stays for as long as a question and its yes can last.
/// </summary>
public sealed class AskedCounts(TimeProvider clock)
{
    /// <summary>Foyer keeps a question for two hours at most, and a yes for half an hour.</summary>
    private static readonly TimeSpan Kept = TimeSpan.FromHours(3);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Whose, string Text), (int Count, DateTimeOffset Until)> counts = new();

    public async Task<int> GetAsync(string whose, string text, Func<Task<int>> count)
    {
        var now = clock.GetUtcNow();
        foreach (var (old, (_, until)) in counts) if (until <= now) counts.TryRemove(old, out _);
        return counts.TryGetValue((whose, text), out var known) ? known.Count : counts.GetOrAdd((whose, text), (await count(), now + Kept)).Count;
    }
}
