using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Foyer.Host.Assistants;

/// <summary>What Foyer needs to know of a tool to allow it, beyond what the assistant is told.</summary>
/// <param name="Part">Whose it is; <see cref="AssistantProof.Home"/> for Foyer's own.</param>
/// <param name="Outside">It reaches beyond Foyer, or doesn't say that it doesn't: a page someone gives the address of, a shop's search.</param>
/// <param name="ForItsAnswer">It changes something, and is called for what it says back.</param>
/// <param name="Free">Needs nobody's yes: it shows only what has been allowed, or asks for more.</param>
internal sealed record ToolFacts(string Name, string Title, string Part, bool Changes, bool Free, IReadOnlyList<string> Methods, AsksFirstAttribute? AsksFirst, Type Class, bool Outside, bool ForItsAnswer);

/// <summary>Every tool of every part, by name.</summary>
internal sealed class ToolSet
{
    private static readonly Type[] Free = [typeof(HomeTools), typeof(AssistantTools)];
    public static readonly Type[] Ours = [.. Free, typeof(NotificationTools)];
    private readonly Dictionary<string, ToolFacts> tools = new(StringComparer.Ordinal);

    public ToolSet(IReadOnlyList<IModule> catalogue)
    {
        foreach (var (part, type) in Ours.Select(t => (AssistantProof.Home, t)).Concat(catalogue.SelectMany(m => m.Tools.Select(t => (m.Info.Id, t)))))
        {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
            {
                if (method.GetCustomAttribute<McpServerToolAttribute>() is not { Name: { } name } tool) continue;
                var facts = new ToolFacts(name, tool.Title ?? name, part, !tool.ReadOnly, Free.Contains(type), method.GetCustomAttribute<RpcAttribute>()?.Names ?? [], method.GetCustomAttribute<AsksFirstAttribute>(), type, tool.OpenWorld, method.IsDefined(typeof(ForItsAnswerAttribute)));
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
