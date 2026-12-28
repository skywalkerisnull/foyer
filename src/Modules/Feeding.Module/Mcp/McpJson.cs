using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Feeding.Contracts.V1;
using Feeding.Module.Web;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using ModelContextProtocol;

namespace Feeding.Module.Mcp;

[JsonConverter(typeof(JsonStringEnumConverter<Entry>))]
public enum Entry { Feed = 1, Nappy, Sleep, Solids, Meal, Dose, Measurement, Reaction, Event }

[JsonConverter(typeof(JsonStringEnumConverter<Size>))]
public enum Size { No, Small, Medium, Large }

[JsonConverter(typeof(JsonStringEnumConverter<Stool>))]
public enum Stool { Wet = 1, Dry }

[JsonConverter(typeof(JsonStringEnumConverter<Colour>))]
public enum Colour { Black = 1, GreenishBrown, Yellow, Pale, Brown, Blood }

[JsonConverter(typeof(JsonStringEnumConverter<Category>))]
public enum Category { Milestone = 1, Health, Medical, Other }

[JsonConverter(typeof(JsonStringEnumConverter<Severity>))]
public enum Severity { Mild = 1, Moderate, Severe }

[JsonConverter(typeof(JsonStringEnumConverter<Scales>))]
public enum Scales { NotSaid, DigitalBaby, MechanicalBaby, Hospital, DigitalAdult, Other }

[JsonConverter(typeof(JsonStringEnumConverter<MeasuredWith>))]
public enum MeasuredWith { NotSaid, Mat, Stadiometer, LengthBoard, Tape, HospitalInfantometer, Other }

[JsonConverter(typeof(JsonStringEnumConverter<Posture>))]
public enum Posture { NotSaid, Lying, Standing }

[JsonConverter(typeof(JsonStringEnumConverter<DayMeal>))]
public enum DayMeal { Breakfast = 1, Lunch, Dinner, Snack }

/// <summary>What the tools share: times as the family says them, and the API's own messages in proto JSON.</summary>
internal sealed class Telling(FeedingClient api, Household home, TimeProvider clock)
{
    private static readonly JsonFormatter Whole = new(JsonFormatter.Settings.Default.WithFormatDefaultValues(true));

    /// <summary>
    /// The foods named in the question a tool asks first, for the tool to say yes to: it runs in the same request only once that question has had its yes. Nothing an assistant sends sets it, and
    /// while it's empty the API refuses.
    /// </summary>
    public IReadOnlyList<int> Yes { get; set; } = [];

    public string Zone => home.Zone.Id;
    public DateOnly Today => home.Today;
    public string Now => Offset(clock.GetUtcNow());

    /// <summary>Its names are the proto's. What only a program needs is left out.</summary>
    public string Of(IMessage message) => Node(message).ToJsonString();

    public string Of(params (string Name, IMessage Value)[] parts) => new JsonObject(parts.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)Node(p.Value)))).ToJsonString();

    public string List<T>(string name, IEnumerable<T> all) where T : IMessage => new JsonObject { [name] = new JsonArray([.. all.Select(m => Node(m))]) }.ToJsonString();

    /// <summary>With every field, so that "not yet" is said and not left out.</summary>
    public string Day(GetTodayResponse today) => new JsonObject { ["now"] = Now, ["today"] = Tidy(JsonNode.Parse(Whole.Format(today))!) }.ToJsonString();

    /// <summary>The same for figures: none is said as 0.</summary>
    public string Figures(IMessage figures) => Tidy(JsonNode.Parse(Whole.Format(figures))!).ToJsonString();

    private JsonNode Node(IMessage message) => Tidy(JsonNode.Parse(JsonFormatter.Default.Format(message))!);

    private JsonNode Tidy(JsonNode node)
    {
        if (node is JsonArray many)
        {
            foreach (var one in many) if (one is not null) Tidy(one);
        }
        else if (node is JsonObject some)
        {
            foreach (var name in (string[])["updateTime", "clientId", "version"]) some.Remove(name);
            foreach (var (name, value) in some.ToList())
            {
                if (value is JsonObject or JsonArray) Tidy(value);
                else if (value is JsonValue v && v.TryGetValue<string>(out var text))
                {
                    if (name is "time" or "awakeSince" || name.EndsWith("Time", StringComparison.Ordinal)) some[name] = Offset(DateTimeOffset.Parse(text, CultureInfo.InvariantCulture));
                    // As the tools take it.
                    else if (name == "kind" && text.StartsWith("ENTRY_KIND_", StringComparison.Ordinal)) some[name] = System.Enum.Parse<Entry>(text["ENTRY_KIND_".Length..], true).ToString();
                }
            }
        }

        return node;
    }

    private string Offset(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, home.Zone).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);

    /// <summary>A time as said there, or as one of these tools gave it. Null for one that was left out.</summary>
    public Timestamp? At(string? time)
    {
        if (string.IsNullOrWhiteSpace(time)) return null;
        if (DateTimeOffset.TryParseExact(time.Trim(), ["yyyy-MM-ddTHH:mm:sszzz", "yyyy-MM-ddTHH:mmzzz"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact)) return Timestamp.FromDateTimeOffset(exact);
        if (!DateTime.TryParseExact(time.Trim().Replace('T', ' '), ["yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) throw new McpException($"Give times as \"2026-12-27 14:30\", not \"{time}\".");
        return LocalTimes.TryToPast(local, home.Zone, clock.GetUtcNow().UtcDateTime, out var utc) ? Timestamp.FromDateTime(utc) : throw new McpException($"The clocks went forward past {time}. Choose another time.");
    }

    public static DateOnly Date(string date) => DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : throw new McpException($"Give dates as YYYY-MM-DD, not \"{date}\".");

    /// <summary>The first instant of the first day, and the one after the last day ends.</summary>
    /// <summary>The sleeps that were over between these, as everywhere: a night is the morning's. The API has them by when they began, so it's asked for the day before too, apart, as it gives 92 days at once.</summary>
    public async Task<IEnumerable<Sleep>> SleepsAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var before = (await api.BetweenAsync<ListSleepsResponse>("sleeps", from.AddDays(-1), from, ct)).Sleeps;
        var now = clock.GetUtcNow().UtcDateTime;
        return (await api.BetweenAsync<ListSleepsResponse>("sleeps", from, to, ct)).Sleeps.Concat(before).Where(s => At(s) >= from && At(s) < to);

        // Longer than a day, one of its times is wrong, and so is one never ended: it's where it began.
        DateTime At(Sleep s) => s.StartTime.ToDateTime() is var began && (s.EndTime?.ToDateTime() ?? now) is var over && over - began <= TimeSpan.FromDays(1) ? over : began;
    }

    public (DateTime From, DateTime To) Span(string from, string to) => (LocalTimes.StartOf(Date(from), home.Zone), LocalTimes.StartOf(Date(to).AddDays(1), home.Zone));

    public string Against(GetDoseCheckResponse check) => home.Against(check);

    /// <summary>In words, for the person who's asked.</summary>
    public string Said(Timestamp at) => home.Local(at).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Changes only what <paramref name="change"/> does, to the record as it is now.</summary>
    public async Task<T> ChangeAsync<T>(string kind, int id, Action<T> change, CancellationToken ct) where T : IMessage, new()
    {
        var record = await api.GetAsync<T>(kind, id, ct);
        change(record);
        try
        {
            await api.ChangeAsync(kind, id, record, Zone, ct);
        }
        catch (ApiChangedException)
        {
            throw new McpException("Someone else changed it just now. Read it again, then decide.");
        }

        return await api.GetAsync<T>(kind, id, ct);
    }

    /// <summary>An argument of a held call, read as the tool itself will read it.</summary>
    public static T Held<T>(IReadOnlyDictionary<string, JsonElement> call, string name)
    {
        try
        {
            if (call.TryGetValue(name, out var value) && value.Deserialize<T>(JsonSerializerOptions.Web) is { } read) return read;
        }
        catch (JsonException)
        {
        }

        throw new McpException($"Check {name}.");
    }

    public static T? HeldOr<T>(IReadOnlyDictionary<string, JsonElement> call, string name) => call.TryGetValue(name, out var value) && value.ValueKind != JsonValueKind.Null ? Held<T>(call, name) : default;

    public const string Once = "A new UUID for each thing logged. Send the same one again if no answer came, and it's still logged once.";

    public static string IdOr(string? clientId) => string.IsNullOrWhiteSpace(clientId) ? Guid.NewGuid().ToString() : clientId;

    /// <summary>Everything somebody or some assistant wrote, on one line and in quotes so it can't pass for Foyer's words. Whole, as what's cut could be what matters.</summary>
    public static string Quoted(string text) => string.Concat(text.EnumerateRunes().Select(r => Rune.GetUnicodeCategory(r) is UnicodeCategory.Format or UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? " " : r.ToString()))
        .Replace('“', '\'').Replace('”', '\'').Replace('"', '\'') is var plain ? $"“{string.Join(' ', plain.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}”" : "";
}
