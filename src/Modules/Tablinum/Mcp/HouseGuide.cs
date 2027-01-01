using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Protobuf;
using ModelContextProtocol;

namespace Tablinum.Mcp;

/// <summary>Tablinum for assistants, offered with the other parts' at <c>/mcp</c>. Every tool calls the API as the person asking.</summary>
internal static class HouseGuide
{
    public static readonly Type[] Tools = [typeof(ThingTools), typeof(UpkeepTools), typeof(RoomTools), typeof(ConsumableTools), typeof(BinTools)];

    public const string Text =
        """
        Tablinum looks after the things in the house (appliances, but also the gutters, the smoke alarms or the lawn): their papers, the jobs that keep them
        going, what those jobs use up, and the trades who are called in. Dates are YYYY-MM-DD in the household's own time zone; call house_overview first for
        today's date and what's due. Costs are in cents. Files (manuals, receipts) are added and opened in Foyer itself: here you see only that they exist.
        A job needn't be for a thing: pest control is for the whole house. One that somebody is booked to do is on the day they come, and not on the day it's due.
        Things in several rooms, such as smoke alarms, have rooms: a job for them is a round, said room by room with check_room. A battery is changed when it's
        said to be low (report_low_battery), never ahead of time, so don't guess when one will be.
        Finishing a job uses up its consumables and sets when it's next due; undo_work takes that back.
        The bins are here too: list_bin_days says which go out and when, "only if full" ones apart. Always name a bin, never only its colour.
        """;

    public static string Json(IMessage message) => JsonFormatter.Default.Format(message);

    public static string Json(string name, IEnumerable<IMessage> all) => new JsonObject { [name] = new JsonArray([.. all.Select(m => JsonNode.Parse(Json(m)))]) }.ToJsonString();

    /// <summary>What a held call is about, by the id in its arguments, read as the API reads it. When it isn't there, nobody is asked.</summary>
    public static T Held<T>(IReadOnlyDictionary<string, JsonElement> call, string argument, IEnumerable<T> all, Func<T, string> id) where T : class =>
        call.TryGetValue(argument, out var value) && value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var asked)
            && all.FirstOrDefault(x => Guid.TryParse(id(x), out var its) && its == asked) is { } found ? found : throw Missing(argument);

    public static T Find<T>(string argument, string said, IEnumerable<T> all, Func<T, string> id) where T : class =>
        Guid.TryParse(said, out var asked) && all.FirstOrDefault(x => Guid.TryParse(id(x), out var its) && its == asked) is { } found ? found : throw Missing(argument);

    private static McpException Missing(string argument) => new($"Not found: check {argument}.");
}
