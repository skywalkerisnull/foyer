using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Prospera.Server.Feeds.Providers;

/// <summary>Reads what a provider answers. Whatever isn't as documented is <see cref="FeedTrouble.NotUnderstood"/>, and nothing of the answer is in that.</summary>
internal static partial class ProviderJson
{
    public static FeedException NotUnderstood() => new(FeedTrouble.NotUnderstood);

    public static JsonElement Object(JsonElement element) => element.ValueKind == JsonValueKind.Object ? element : throw NotUnderstood();

    /// <summary>The objects of a list that has to be there.</summary>
    public static IEnumerable<JsonElement> List(JsonElement element, string name) =>
        Object(element).TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Select(Object) : throw NotUnderstood();

    /// <summary>More banks, or accounts at all of them, than any home has. A list that goes on past it isn't one to go by.</summary>
    public const int MostBanks = 100, MostAccounts = 1_000;

    /// <summary>All of a list, unless there are more than there could be.</summary>
    public static List<T> Few<T>(this IEnumerable<T> list, int most)
    {
        var some = list.Take(most + 1).ToList();
        return some.Count <= most ? some : throw NotUnderstood();
    }

    /// <summary>Null when it isn't there, or isn't text.</summary>
    public static string? Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>An object inside another; null when it isn't there.</summary>
    public static JsonElement? Inside(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    /// <summary>An id to ask for something by. It goes in an address, so it is nothing that could lead elsewhere.</summary>
    public static string Reference(JsonElement element, string name) => Text(element, name) is { } text && ReferenceShape().IsMatch(text) ? text : throw NotUnderstood();

    /// <summary>The bank's own day, only as it was written. A time is never made a day of: which one depends on where.</summary>
    public static DateOnly? Day(string? text) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    /// <summary>Null when it isn't said, and when it is only a day, which says nothing of when on it.</summary>
    public static DateTimeOffset? Instant(string? text) =>
        text is { Length: > 10 } && WithZone().IsMatch(text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, out var at) ? at : null;

    [GeneratedRegex(@"\A(?=.*[A-Za-z0-9])[A-Za-z0-9_\-:.~|=]{1,200}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReferenceShape();

    [GeneratedRegex(@"(Z|[+\-]\d\d:?\d\d)\z", RegexOptions.CultureInvariant)]
    private static partial Regex WithZone();
}
