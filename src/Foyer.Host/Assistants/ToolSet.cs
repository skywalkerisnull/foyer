using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Foyer.Host.Assistants;

/// <summary>What Foyer needs to know of a tool to allow it, beyond what the assistant is told.</summary>
/// <param name="Part">Whose it is; one of <see cref="AssistantProof.Own"/> for Foyer's.</param>
/// <param name="Outside">It reaches beyond Foyer, or doesn't say that it doesn't: a page someone gives the address of, a shop's search.</param>
/// <param name="ForItsAnswer">It changes something, and is called for what it says back.</param>
/// <param name="Ids">What its arguments are the ids of, where their names don't say (<see cref="IdOfAttribute"/>).</param>
/// <param name="Times">The arguments that mean now when they're left out (<see cref="NowIfLeftOutAttribute"/>).</param>
/// <param name="Free">Needs nobody's yes: it shows only what has been allowed, or asks for more.</param>
internal sealed record ToolFacts(string Name, string Title, string Part, bool Changes, bool Free, IReadOnlyList<string> Methods, AsksFirstAttribute? AsksFirst, Type Class, bool Outside, bool ForItsAnswer, IReadOnlyDictionary<string, string> Ids, IReadOnlySet<string> Times)
{
    /// <summary>The argument by which a part does something once however often it's sent: a new UUID for each thing.</summary>
    public const string OnceId = "clientId";
    /// <summary>How a time that was left out is written in.</summary>
    public const string TimeFormat = "yyyy-MM-ddTHH:mm:sszzz";

    /// <summary>
    /// A call that waits for someone's yes, with what would otherwise be settled when they give it: the time, where it's left out for now, and the id it's done once by.
    /// </summary>
    /// <param name="ownId">Whether the id is always Foyer's. Otherwise one that was given is kept: an assistant sends it again when no answer came.</param>
    public JsonObject Filled(Tool tool, JsonObject arguments, DateTimeOffset now, TimeZoneInfo zone, bool ownId)
    {
        var filled = arguments.DeepClone().AsObject();
        foreach (var time in Times.Where(t => IsLeftOut(filled, t)))
        {
            var there = TimeZoneInfo.ConvertTime(now, zone);
            filled[time] = there.AddTicks(-(there.Ticks % TimeSpan.TicksPerMinute)).ToString(TimeFormat, CultureInfo.InvariantCulture);
        }

        if (tool.InputSchema.TryGetProperty("properties", out var takes) && takes.TryGetProperty(OnceId, out _) && (ownId || IsLeftOut(filled, OnceId))) filled[OnceId] = Guid.NewGuid().ToString();
        return filled;
    }

    private static bool IsLeftOut(JsonObject arguments, string name) => arguments[name] is not { } value || (value.GetValueKind() == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetValue<string>()));
}

/// <summary>Every tool of every part, by name.</summary>
internal sealed class ToolSet
{
    private static readonly Type[] Free = [typeof(HomeTools), typeof(AssistantTools), typeof(Calendar.AroundTools)];
    public static readonly Type[] Ours = [.. Free, typeof(NotificationTools), typeof(Weather.WeatherTools)];
    private readonly Dictionary<string, ToolFacts> tools = new(StringComparer.Ordinal);

    public ToolSet(IReadOnlyList<IModule> catalogue)
    {
        foreach (var (part, type) in Ours.Select(t => (t == typeof(Weather.WeatherTools) ? AssistantProof.Weather : AssistantProof.Home, t)).Concat(catalogue.SelectMany(m => m.Tools.Select(t => (m.Info.Id, t)))))
        {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
            {
                if (method.GetCustomAttribute<McpServerToolAttribute>() is not { Name: { } name } tool) continue;
                var facts = new ToolFacts(name, tool.Title ?? name, part, !tool.ReadOnly, Free.Contains(type), method.GetCustomAttribute<RpcAttribute>()?.Names ?? [], method.GetCustomAttribute<AsksFirstAttribute>(), type, tool.OpenWorld, method.IsDefined(typeof(ForItsAnswerAttribute)),
                    method.GetParameters().Where(p => p.IsDefined(typeof(IdOfAttribute))).ToDictionary(p => p.Name!, p => p.GetCustomAttribute<IdOfAttribute>()!.Kind, StringComparer.Ordinal),
                    method.GetParameters().Where(p => p.IsDefined(typeof(NowIfLeftOutAttribute))).Select(p => p.Name!).ToHashSet(StringComparer.Ordinal));
                if (!tools.TryAdd(name, facts)) throw new InvalidOperationException($"Two tools are called '{name}'.");
            }
        }
    }

    public ToolFacts? Find(string name) => tools.GetValueOrDefault(name);

    /// <summary>The tools that have these words in their name or about them, the best first; at most eight.</summary>
    public static IReadOnlyList<Tool> Matching(IEnumerable<McpServerTool> tools, string[] words) =>
        [.. tools.Select(t => (Tool: t.ProtocolTool, Score: words.Sum(w => (t.ProtocolTool.Name.Contains(w, StringComparison.OrdinalIgnoreCase) ? 2 : 0) + ($"{t.ProtocolTool.Title} {t.ProtocolTool.Description}".Contains(w, StringComparison.OrdinalIgnoreCase) ? 1 : 0))))
            .Where(t => t.Score > 0).OrderByDescending(t => t.Score).Take(8).Select(t => t.Tool)];

    /// <summary>What a call of a tool that asks first would do, in its part's words; null when this one needn't ask. Only where <see cref="AsksFirstAttribute.Says"/> is given.</summary>
    public static (IReadOnlyList<string> Methods, Func<Task<string?>> Ask) Says(IServiceProvider services, ToolFacts tool, IReadOnlyDictionary<string, JsonElement> arguments, CancellationToken ct)
    {
        var says = tool.Class.GetMethod(tool.AsksFirst!.Says!, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) ?? throw new InvalidOperationException($"{tool.Class.Name} has no {tool.AsksFirst.Says}.");
        return (says.GetCustomAttribute<RpcAttribute>()?.Names ?? [], () => (Task<string?>)says.Invoke(ActivatorUtilities.CreateInstance(services, tool.Class), [arguments, ct])!);
    }
}
