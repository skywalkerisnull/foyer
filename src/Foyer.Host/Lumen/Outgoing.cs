using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Foyer.Host.Models;

namespace Foyer.Host.Lumen;

/// <summary>
/// What goes to one model for one answer. <see cref="Gateway"/> takes nothing else, and there's no making one without what every part Lumen may look in keeps
/// back: a name typed or said earlier could be one only the part that isn't answering knows to hide. All that's added has the names taken out here.
/// </summary>
internal sealed class Outgoing
{
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly IReadOnlyList<(ModuleInfo Part, Hidden? Hidden)> all;
    private readonly NameHiding hiding;
    private readonly JsonArray messages = [];

    private Outgoing(Model to, IReadOnlyList<(ModuleInfo Part, Hidden? Hidden)> all)
    {
        (To, this.all) = (to, all);
        hiding = new(all.Where(a => a.Hidden is not null).Select(a => (a.Part.Id, a.Hidden!)));
    }

    /// <summary>The one model it goes to, and with it who receives it.</summary>
    public Model To { get; }

    /// <summary>What starts the entry in <see cref="Kept"/> that says who received it. No part's id can.</summary>
    private const string Receiver = "@to:";
    public static string ToOf(string sentTo) => Receiver + ModelChoices.KeyOf(sentTo);
    public static bool WentElsewhere(string[] kept, string sentTo) => kept.Any(k => k.StartsWith(Receiver, StringComparison.Ordinal) && k != ToOf(sentTo));

    /// <summary>The parts whose names it can keep back, and so the only ones anything may come from.</summary>
    public IReadOnlyList<ModuleInfo> Parts => [.. all.Select(a => a.Part)];

    /// <summary>Who receives it, and what's kept back, by part, as a message said under it remembers it.</summary>
    public string[] Kept => [ToOf(To.SentTo), .. all.Select(a => $"{a.Part.Id}:{NameHiding.KeyOf(a.Hidden)}")];

    /// <summary>For one part's own question, with what it said to keep back.</summary>
    public static Outgoing Of(Model to, ModuleInfo part, Hidden hidden) => new(to, [(part, hidden)]);

    /// <summary>Asks each part what to keep back, as the person asking. One that can't say means there's no answer.</summary>
    public static async Task<Outgoing> OpenAsync(Model to, IReadOnlyList<ModuleInfo> parts, Func<ModuleInfo, ILumen> of, IServiceProvider services, TimeSpan patience, TimeProvider clock, CancellationToken ct)
    {
        if (parts.Count == 0) throw new NoAnswerException("Lumen can't look in any part for you just now.");
        var all = new List<(ModuleInfo, Hidden?)>();
        foreach (var part in parts)
        {
            try
            {
                all.Add((part, await of(part).HidingAsync(services, ct).WaitAsync(patience, clock, ct)));
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                throw new NoAnswerException($"{part.Name} isn't answering, so Lumen can't tell which names to keep back. Nothing was sent. Try again in a minute.", NoAnswer.NothingHidden);
            }
        }

        return new(to, all);
    }

    /// <summary>Any of it may have reached the gateway, and so been read and paid for, whatever came back.</summary>
    public bool Went { get; set; }

    public bool Has(string part) => all.Any(a => a.Part.Id == part);

    /// <summary>
    /// Whether something said before may go: it went to the same recipient, looked up or not, and every part Lumen could look in then is one it can now, keeping back the same names. Otherwise there may be a name in it that
    /// nothing here would take out. One that never got as far as being hidden has only the parts' names: the question being asked may go, and nothing said before it.
    /// </summary>
    public bool Covers(string[] kept, bool asking) => kept.Contains(ToOf(To.SentTo)) && kept.All(k => Kept.Contains(k) || (asking && !k.Contains(':', StringComparison.Ordinal) && Has(k)));

    public string Out(string text) => hiding.Out(text);
    public string Back(string text) => hiding.Back(text);

    /// <param name="code">Made from our own code, and goes after it as it is: a child called Rose is no reason to call a property something else.</param>
    /// <param name="pictures">JPEGs that go with it. No name is looked for in one.</param>
    public void Say(string role, string text, string code = "", IReadOnlyList<byte[]>? pictures = null)
    {
        var said = Out(text) + code;
        JsonNode content = said;
        if (pictures is { Count: > 0 })
        {
            HasPictures = true;
            content = new JsonArray([new JsonObject { ["type"] = "text", ["text"] = said },
                .. pictures.Select(p => new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(p) } })]);
        }

        messages.Add(new JsonObject { ["role"] = role, ["content"] = content });
    }

    public bool HasPictures { get; private set; }

    /// <summary>What the model asked for, back to it with the answers. Its own words, which had no names in them; <paramref name="text"/> has had them put back.</summary>
    public void Asked(string text, Ending end)
    {
        var asked = new JsonObject { ["role"] = "assistant", ["content"] = text.Length > 0 ? Out(text) : null };
        if (end.Thinking.Length > 0) asked["reasoning_content"] = end.Thinking;
        asked["tool_calls"] = new JsonArray([.. end.Tools.Select(t => new JsonObject { ["id"] = t.Id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = t.Name, ["arguments"] = t.Arguments } })]);
        messages.Add(asked);
    }

    public void Found(ToolAsk ask, string answer, int most)
    {
        var text = Each(answer, Out, out _);
        messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = ask.Id, ["content"] = text.Length <= most ? text : LumenText.Cut(text, most) + "… (the rest is left out: ask for less)" });
    }

    /// <summary>A copy, for one request.</summary>
    public JsonNode Messages() => messages.DeepClone();

    /// <summary>Does something to a text, or to each value in it when it's JSON, where an escape could hide a name.</summary>
    internal static string Each(string text, Func<string, string> change, out bool json)
    {
        var node = Json(text);
        json = node is not null;
        return node is null ? change(text) : Walk(node)!.ToJsonString(Plain);

        JsonNode? Walk(JsonNode? of)
        {
            switch (of)
            {
                case JsonObject o:
                    var made = new JsonObject();
                    var changed = o.Select(p => (Key: change(p.Key), p.Value)).ToList();
                    var taken = changed.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
                    foreach (var (key, value) in changed)
                    {
                        // A name written two ways is hidden as one. Both are kept: "mise-child-1" and "mise-child-1 (2)".
                        var its = key;
                        for (var n = 2; made.ContainsKey(its); n++) if (taken.Add($"{key} ({n})")) its = $"{key} ({n})";
                        made[its] = Walk(value);
                    }

                    return made;
                case JsonArray a: return new JsonArray([.. a.Select(Walk)]);
                default: return of?.GetValueKind() == JsonValueKind.String ? JsonValue.Create(change(of.GetValue<string>())) : of?.DeepClone();
            }
        }
    }

    internal static JsonNode? Json(string text)
    {
        if (text.AsSpan().TrimStart() is not ['{' or '[', ..]) return null;
        try
        {
            var node = JsonNode.Parse(text);
            // Reads it through: a key given twice, or half a character, is only noticed then.
            Read(node);
            return node;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }

        static void Read(JsonNode? of)
        {
            if (of is JsonObject o) foreach (var (_, value) in o) Read(value);
            else if (of is JsonArray a) foreach (var one in a) Read(one);
            else if (of?.GetValueKind() == JsonValueKind.String) _ = of.GetValue<string>();
        }
    }
}
