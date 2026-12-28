using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Foyer.Host.Parts;
using Grpc.AspNetCore.Server;
using Microsoft.AspNetCore.DataProtection;

namespace Foyer.Host.Assistants;

/// <summary>
/// Goes with each call the front makes for an assistant: this token may be used for these methods of this part, for half a minute. Made with
/// the keys the containers share, so nothing outside can make one, and one that arrives from outside is no use without its token.
/// </summary>
internal sealed class AssistantProof(IDataProtectionProvider keys, ModuleSet modules, TimeProvider clock)
{
    /// <summary>For what's Foyer's own rather than a part's: notifications.</summary>
    public const string Home = "home";
    /// <summary>Foyer's own too, and asked for by itself: it says which town they live in.</summary>
    public const string Weather = "weather";

    /// <summary>What an assistant is let use of Foyer's own, each by itself. One that's new is a new row: what someone has agreed to never grows.</summary>
    public static readonly IReadOnlyList<(string Id, string Name, string About)> Own = [(Home, "Notifications", "Their notifications, and clearing what needs a look"), (Weather, "Weather", "The weather at home, and which town that is")];
    public static bool IsOwn(string part) => Own.Any(o => o.Id == part);

    private static readonly TimeSpan Lasts = TimeSpan.FromSeconds(30);
    private readonly IDataProtector protector = keys.CreateProtector("foyer.assistant-call.v1");

    private sealed record Said(string Token, string Part, string[] Methods, DateTimeOffset Until);

    public string Make(string token, string part, IEnumerable<string> methods) =>
        protector.Protect(JsonSerializer.Serialize(new Said(Hash(token), part, [.. methods], clock.GetUtcNow() + Lasts)));

    /// <summary>Whether this request is one it was made for.</summary>
    public bool Covers(HttpContext context)
    {
        if (context.Request.Headers[AssistantCall.Header] is not [{ Length: > 0 } header] || context.Request.Headers.Authorization is not [{ } authorization] || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;
        Said? said;
        try
        {
            said = JsonSerializer.Deserialize<Said>(protector.Unprotect(header));
        }
        catch (CryptographicException)
        {
            return false;
        }

        var part = PartGate.PartOf(context.Request.Path, modules);
        if (said is null || said.Until < clock.GetUtcNow() || said.Token != Hash(authorization[7..].Trim()) || (part is null ? !IsOwn(said.Part) : said.Part != part)) return false;
        // On its way through the front to a part in another container, which asks this itself.
        if (part is not null && modules.Remote.ContainsKey(part)) return true;
        return MethodOf(context) is { } method && said.Methods.Contains(method, StringComparer.Ordinal);
    }

    private static string? MethodOf(HttpContext context)
    {
        if ((context.Request.Path.Value ?? "").Split('/') is [_, _, "_parts", var asked]) return Shared(asked);
        var about = context.GetEndpoint()?.Metadata;
        return about?.GetMetadata<GrpcMethodMetadata>()?.Method.Name ?? about?.GetMetadata<IEndpointNameMetadata>()?.EndpointName;
    }

    /// <summary>What the front asks every part for: "search", "attention".</summary>
    private static string Shared(string asked) => "_parts/" + asked;

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
