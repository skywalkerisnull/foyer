using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Feeding.Contracts.V1;
using Feeding.Module.Web;
using Foyer;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using ModelContextProtocol;

namespace Feeding.Module.Mcp;

[JsonConverter(typeof(JsonStringEnumConverter<Entry>))]
public enum Entry { Feed = 1, Nappy, Sleep, Solids, Meal, Dose, Measurement, Reaction, Event }

[JsonConverter(typeof(JsonStringEnumConverter<Size>))]
public enum Size { No, Small, Medium, Large, NotSaid }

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
internal sealed class Telling(FeedingClient api, Uses uses, Household home, TimeProvider clock)
{
    private static readonly JsonFormatter Whole = new(JsonFormatter.Settings.Default.WithFormatDefaultValues(true));

    /// <summary>
    /// The foods named in the question a tool asks first, for the tool to say yes to: it runs in the same request only once that question has had its yes. Nothing an assistant sends sets it, and
    /// while it's empty the API refuses.
    /// </summary>
    public IReadOnlyList<int> Yes { get; set; } = [];

    /// <summary>The same for the other children it's also for: each child with a food, as also_if_reacted has it.</summary>
    public IReadOnlyList<string> AlsoYes { get; set; } = [];

    public const string Child = "Whose, by name or by id from list_children. Needed when there's more than one.";
    public const string AlsoFor = "Other children it's for as well, by name or id: each gets a record of their own, all of them or none. Leave out unless the person says so.";

    /// <summary>Whose it is, or that it's every child's, once a tool has asked for either: every answer and question says so first. Null with one child.</summary>
    private string? whose;
    private bool everyones;
    private string? note;

    /// <summary>
    /// The child a tool was told of, for its calls to be about (<see cref="Only"/>). Null when none was said and there's only one. With several it's refused, saying who there are: one who's put away counts,
    /// as what's meant could be theirs.
    /// </summary>
    /// <param name="feature">What the tool is of, where the API would answer it all the same: refused when that's off for this child.</param>
    public async Task<Baby?> ChildAsync(string? said, string? feature = null)
    {
        var child = await FoundAsync(said);
        if (feature is null || (child ?? (await api.BabiesAsync()).FirstOrDefault()) is not { } theirs || uses.Of(theirs)[feature]) return child;
        using (api.Only(theirs)) throw new McpException(await uses.SaysAsync(feature));
    }

    private async Task<Baby?> FoundAsync(string? said)
    {
        var all = await api.BabiesAsync();
        if (string.IsNullOrWhiteSpace(said))
        {
            if (all.Count <= 1) return null;
            throw new McpException($"Say which child, in child, by name or id: {string.Join(", ", all.Select(b => $"{AsksFirstAttribute.Named(Words.Name(all, b))} (id {b.Id}{(b.PutAway ? ", put away" : "")})"))}. Ask the person if they haven't said.");
        }

        var child = (await ChildrenAsync([said]))[0];
        if (all.Count > 1) whose = Words.Name(all, child);
        return child;
    }

    /// <summary>For what's the household's, which is no child's: one of them to ask the API as, when there are several. Nothing that's only theirs is then said (<see cref="Of(IMessage)"/>).</summary>
    public async Task<Baby?> AnyoneAsync(string? feature = null)
    {
        var all = await api.BabiesAsync();
        if (all.Count <= 1) return null;
        everyones = true;
        // One child without it doesn't stop what's every child's.
        return all.Where(b => feature is null || uses.Of(b)[feature]).OrderBy(b => b.PutAway).FirstOrDefault() ?? all[0];
    }

    /// <summary>Until it's disposed every call is about this one. To be used in the tool's own method: set in one that's awaited, it's gone when that returns.</summary>
    public IDisposable? Only(Baby? child) => child is null ? null : api.Only(child);

    /// <summary>Words of an answer or a question, with whose it is first when there are several.</summary>
    public string Say(string words) => everyones ? $"For every child: {words}" : whose is null ? words : $"For {AsksFirstAttribute.Named(whose)}: {words}";

    /// <summary>The same for what every child shares, of something that's also about one.</summary>
    public string SayAll(string words) => everyones || whose is not null ? $"For every child: {words}" : words;

    /// <summary>
    /// That these foods go in every child's list, though they're logged for one, for the question. The answer says so too, as its note. Nothing with one child. It's as true of one that was there already.
    /// To be asked for once it's known whose it is.
    /// </summary>
    public string? Shared(IEnumerable<string> added)
    {
        var names = added.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (whose is null || names.Count == 0) return null;
        const string Where = "in the household's list of foods, for every child.";
        note = $"{Named(names)} {(names.Count > 1 ? "are" : "is")} {Where}";
        return $"{Named(names)} {(names.Count > 1 ? "go" : "goes")} {Where}";
    }

    public async Task<IReadOnlyList<Baby>> ChildrenAsync(string[]? said)
    {
        if (said is not { Length: > 0 }) return [];
        var all = await api.BabiesAsync();
        return [.. said.Select(one => all.Where(b => string.Equals(Words.Name(all, b), one.Trim(), StringComparison.CurrentCultureIgnoreCase) || one.Trim() == $"{b.Id}").ToList() is [var found]
            ? found : throw new McpException($"“{one}” isn't one child's name or id. list_children says who there are.")).DistinctBy(b => b.Id)];
    }

    /// <summary>" for “Wren” and “Jay”", for a question about something for one of several.</summary>
    public async Task<string> ForAsync(IEnumerable<Baby> children) => await api.BabiesAsync() is var all && all.Count > 1 && children.Select(c => AsksFirstAttribute.Named(Words.Name(all, c))).ToList() is { Count: > 0 } names
        ? $" for {(names.Count > 1 ? $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}" : names[0])}" : "";

    /// <summary>
    /// The question about what children have reacted to, put child by child: <paramref name="these"/> is asked in work about each, and gives the foods that are new to them. The first is the
    /// child it's about, whose yes is <see cref="Yes"/>, and the others' go in <see cref="AlsoYes"/>. Null when there's nothing to ask.
    /// </summary>
    public async Task<string?> AskEachAsync(Baby? first, IReadOnlyList<Baby> others, bool askFirst, Func<Task<IEnumerable<Food>>> these)
    {
        var (says, yes) = (new List<string>(), new List<string>());
        if (askFirst)
        {
            using var whose = first is null ? null : api.Only(first);
            var (text, asked) = Reacted(await these());
            Yes = asked;
            if (text is not null) says.Add(others.Count > 0 && first is not null ? $"{AsksFirstAttribute.Named(Words.Name(await api.BabiesAsync(), first))}: {text}" : text);
        }

        foreach (var child in others)
        {
            using var whose = api.Only(child);
            var (text, asked) = Reacted(await these());
            if (text is null) continue;
            says.Add($"{AsksFirstAttribute.Named(Words.Name(await api.BabiesAsync(), child))}: {text}");
            yes.AddRange(asked.Select(f => $"{child.Id}-{f}"));
        }

        AlsoYes = yes;
        return says.Count == 0 ? null : string.Join(' ', says);
    }

    /// <summary>The same for what's put in a shared food or meal: over every child who isn't put away, each with a yes of their own when there are several.</summary>
    public async Task<string?> AskAllAsync(Func<Task<IEnumerable<Food>>> these) => await api.BabiesAsync() is { Count: > 1 } all ? await AskEachAsync(null, [.. all.Where(b => !b.PutAway)], false, these) : await AskEachAsync(null, [], true, these);

    /// <summary>The question about those of these that one child has reacted to, and which they are.</summary>
    public static (string? Text, IReadOnlyList<int> Asked) Reacted(IEnumerable<Food> these)
    {
        var asked = these.Where(f => f.State == FoodState.Reacted).DistinctBy(f => f.Id).ToList();
        return (asked.Count == 0 ? null : $"A reaction to {Named(asked.Select(f => f.Name))}, or to something that counts with {(asked.Count > 1 ? "them" : "it")}, is recorded. Ask your doctor before giving {(asked.Count > 1 ? "them" : "it")} again.", [.. asked.Select(f => f.Id)]);
    }

    /// <summary>All of them, as a yes is to each.</summary>
    public static string Named(IEnumerable<string> names) => names.Distinct().Select(AsksFirstAttribute.Named).ToList() is var all && all.Count > 1 ? $"{string.Join(", ", all.SkipLast(1))} and {all[^1]}" : string.Concat(all);

    /// <summary>What was made, and for each of the others by name.</summary>
    public async Task<string> OfAsync(CreateServingsResponse made)
    {
        JsonNode Servings(IEnumerable<Serving> all) => new JsonArray([.. all.Select(s => Node(s))]);
        var said = new JsonObject { ["servings"] = Servings(made.Servings) };
        if (made.Also.Count == 0) return Told(said);
        var babies = await api.BabiesAsync();
        said["also"] = new JsonArray([.. made.Also.Select(a => (JsonNode)new JsonObject { ["child"] = Words.Name(babies, babies.First(b => b.Id == a.BabyId)), ["childId"] = a.BabyId, ["servings"] = Servings(a.Servings) })]);
        return Told(said);
    }

    public string Zone => home.Zone.Id;
    public DateOnly Today => home.Today;
    public string Now => Offset(clock.GetUtcNow());

    /// <summary>Its names are the proto's. What only a program needs is left out.</summary>
    public string Of(IMessage message)
    {
        // Asked as one of several, about what's all of theirs.
        if (everyones && message is Food f)
        {
            (f.State, f.FirstGiven, f.LastGiven, f.TimesGiven, f.LastHad, f.FirstHad, f.FirstHadVia, f.NamedReacted, f.WithinReacted) = (FoodState.Unspecified, "", "", 0, "", "", "", false, false);
            f.ClearUsualEveryDays();
        }
        else if (everyones && message is Meal m) (m.LastGiven, m.TimesGiven, m.Reacted, m.NamedReacted, m.WithinReacted) = ("", 0, false, false, false);
        else if (everyones && message is Medicine d) (d.Active, d.Status, d.ForBaby) = (false, null, null);
        return Told(Node(message).AsObject());
    }

    /// <summary>Whose it is, first.</summary>
    private string Told(JsonObject answer)
    {
        if (everyones) answer.Insert(0, "for", "every child");
        else if (whose is not null) answer.Insert(0, "child", whose);
        if (note is not null) answer["note"] = note;
        return answer.ToJsonString();
    }

    public string Of(params (string Name, IMessage Value)[] parts) => Told(new JsonObject(parts.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)Node(p.Value)))));

    /// <param name="off">What's turned off, by id: said, as nothing of it isn't none.</param>
    public string List<T>(string name, IEnumerable<T> all, IReadOnlyList<string>? off = null) where T : IMessage
    {
        var answer = new JsonObject { [name] = new JsonArray([.. all.Select(m => Node(m))]) };
        if (off is { Count: > 0 }) answer["turnedOff"] = new JsonArray([.. off.Select(f => (JsonNode)f)]);
        return Told(answer);
    }

    /// <summary>With every field, so that "not yet" is said and not left out.</summary>
    public string Day(GetTodayResponse today)
    {
        var day = Tidy(JsonNode.Parse(Whole.Format(today))!).AsObject();
        // Of what's turned off nothing is said but that: a nought would be taken for none.
        foreach (var name in today.TurnedOff.SelectMany(f => Days.GetValueOrDefault(f, []))) day.Remove(name);
        if (today.TurnedOff.Count == 0) day.Remove("turnedOff");
        return Told(new JsonObject { ["now"] = Now, ["today"] = day });
    }

    private static readonly IReadOnlyDictionary<string, string[]> Days = new Dictionary<string, string[]>
    {
        [Switches.Feeds] = ["lastFeed", "feeds", "breastMinutes", "ebmMl", "formulaMl"], [Switches.Nappies] = ["lastNappy", "nappies", "wet", "dirty"], [Switches.Sleep] = ["currentSleep", "awakeSince", "sleeps", "sleepMinutes"],
        [Switches.VitaminD] = ["vitaminD"], [Switches.Medicines] = ["medicines"],
    };

    /// <summary>The same for figures: none is said as 0.</summary>
    public string Figures(IMessage figures) => Told(Tidy(JsonNode.Parse(Whole.Format(figures))!).AsObject());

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
