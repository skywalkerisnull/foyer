using System.Reflection;
using ModelContextProtocol.Server;

namespace Foyer.Host.Assistants;

/// <summary>What Foyer needs to know of a tool to allow it, beyond what the assistant is told.</summary>
/// <param name="Part">Whose it is; <see cref="AssistantProof.Home"/> for Foyer's own.</param>
/// <param name="Free">Needs nobody's yes: it shows only what has been allowed, or asks for more.</param>
internal sealed record ToolFacts(string Name, string Title, string Part, bool Changes, bool Free, IReadOnlyList<string> Methods, AsksFirstAttribute? AsksFirst, Type Class);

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
                var facts = new ToolFacts(name, tool.Title ?? name, part, !tool.ReadOnly, Free.Contains(type), method.GetCustomAttribute<RpcAttribute>()?.Names ?? [], method.GetCustomAttribute<AsksFirstAttribute>(), type);
                if (!tools.TryAdd(name, facts)) throw new InvalidOperationException($"Two tools are called '{name}'.");
            }
        }
    }

    public ToolFacts? Find(string name) => tools.GetValueOrDefault(name);
}
