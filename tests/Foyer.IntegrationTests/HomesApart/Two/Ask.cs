using System.Text;
using System.Text.RegularExpressions;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>Something to ask Foyer, with each id of the first home's in it between « and ». So the same can be asked about the other home's things, and about what nobody has.</summary>
/// <param name="Name">What answers it: an endpoint's pattern, or a tool.</param>
public sealed partial record Ask(string Name, string Verb, string Path, string? Body = null, string Type = "application/json")
{
    public static string Marked(string id) => $"«{id}»";

    public IReadOnlyList<string> Ids => [.. Held().Matches(Path + Body).Select(m => m.Groups[1].Value).Distinct()];

    /// <summary>With each id changed as said.</summary>
    public (string Path, string? Body) With(Func<string, string> id) => (Said(Path, id), Body is null ? null : Said(Body, id));

    private static string Said(string text, Func<string, string> id) => Held().Replace(text, m => id(m.Groups[1].Value));

    /// <summary>Marks the ids in something that was found, such as a link on a page.</summary>
    public static string Mark(string text, Own own, IReadOnlySet<string> same) => Theirs.Id().Replace(text, m => !same.Contains(m.Value.ToLowerInvariant()) && own.Has(m.Value.ToLowerInvariant()) ? Marked(m.Value.ToLowerInvariant()) : m.Value);

    public HttpRequestMessage Request(Func<string, string> id)
    {
        var (path, body) = With(id);
        // Another go at a form, or what it did the first time would be all it ever said.
        body = body is null ? null : Once().Replace(body, _ => Guid.NewGuid().ToString());
        var request = new HttpRequestMessage(new HttpMethod(Verb), path);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, Type);
        return request;
    }

    public override string ToString() => $"{Verb} {Path} {(Body is { Length: > 400 } ? Body[..400] + "…" : Body)}";

    [GeneratedRegex("«([^«»]+)»")]
    private static partial Regex Held();

    [GeneratedRegex("(?<=sent_once=)[0-9a-f-]{36}")]
    private static partial Regex Once();
}
