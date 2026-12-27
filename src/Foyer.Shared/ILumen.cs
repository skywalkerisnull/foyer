using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Foyer;

/// <summary>
/// What a part adds to Lumen (ADR-0011), on its <see cref="IModule"/>: only a part with it, and with tools, can be turned on there. Everything in it may be left as it is.
/// It's used in the front, wherever the part runs, so it uses only what <see cref="IModule.AddClient"/> adds.
/// </summary>
public interface ILumen
{
    /// <summary>What Lumen should know and keep to here, besides <see cref="IModule.ToolsGuide"/>, which it's given too.</summary>
    string? LumenGuide => null;

    /// <summary>Two or three things worth asking, as someone would say them.</summary>
    IReadOnlyList<string> Questions => [];

    /// <summary>What never goes to the model, such as a child's name. Asked before each answer, as the person asking. When it can't be had nothing is sent, and there's no answer until it can.</summary>
    Task<IHiding?> HidingAsync(IServiceProvider services, CancellationToken ct) => Task.FromResult<IHiding?>(null);
}

/// <summary>Takes something out of what's sent to a model, and puts it back in what comes from it.</summary>
public interface IHiding
{
    /// <summary>The same for as long as the same things are hidden, and different otherwise. What was said under another isn't sent again.</summary>
    string Key { get; }

    /// <summary>A question, an instruction, or one value in a tool's answer, without it.</summary>
    string Out(string text);

    /// <summary>What the model wrote, or one value it gives a tool, with it again.</summary>
    string Back(string text);
}

/// <summary>Names, each swapped for "child-1", "child-2" and so on: the model can still tell one from another.</summary>
public sealed class NameHiding : IHiding
{
    private readonly List<(Regex Name, string Instead, Regex Written, string Given)> all;

    /// <param name="kind">"child". One lower-case word, a different one for each use.</param>
    public NameHiding(string kind, IEnumerable<string> names)
    {
        all = [.. names.Select(n => n.Normalize().Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
            .Select((n, i) => (Whole(string.Join(@"\s+", n.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape))), $"{kind}-{i + 1}", Whole($@"{Regex.Escape(kind)}[-\s]{i + 1}"), n))
            // "Mary Ann" before "Mary".
            .OrderByDescending(n => n.Item4.Length)];
        Key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', all.Select(n => $"{n.Instead}={n.Given}")))))[..16];
        static Regex Whole(string word) => new($@"(?<![\p{{L}}\p{{N}}]){word}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public string Key { get; }
    public string Out(string text) => all.Aggregate(text.Normalize(), (t, n) => n.Name.Replace(t, n.Instead));
    public string Back(string text) => all.Aggregate(text, (t, n) => n.Written.Replace(t, _ => n.Given));
}
