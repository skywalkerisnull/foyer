using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Grpc.AspNetCore.Server;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>Every page, piece of a page, file and form: by Foyer's own list of its addresses, and as the pages themselves ask for them, link by link and form by form.</summary>
public sealed partial class Pages : IDisposable
{
    public sealed record Address(string Verb, string Route, string Part, RouteEndpoint Endpoint)
    {
        public string Name => $"{Verb} {Route}";
        public Type? Page => Endpoint.Metadata.GetMetadata<ComponentTypeMetadata>()?.Type;
    }

    private const string AskedBy = "X-Test-Ask";
    private readonly Own own;
    private readonly IReadOnlySet<string> same;
    private readonly string me = Guid.NewGuid().ToString("N");
    private readonly ConcurrentDictionary<string, int> seen = [];
    private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> values = [];
    private readonly IDisposable listening;
    private readonly (string Verb, string Name, TemplateMatcher Matcher, decimal Order)[] matchers;

    public IReadOnlyList<Address> All { get; }

    /// <summary>What was asked, by name: an endpoint that's been matched with something of ours asking.</summary>
    public ConcurrentDictionary<string, bool> Asked { get; } = new();

    /// <summary>What the pages link to, and what they post.</summary>
    public ConcurrentQueue<Ask> Links { get; } = new();
    public ConcurrentQueue<Ask> Forms { get; } = new();

    public Pages(Arrangement foyer, Own own, IReadOnlySet<string> same)
    {
        (this.own, this.same) = (own, same);
        All = [.. foyer.Front.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<GrpcMethodMetadata>() is null && e.Metadata.GetMetadata<HubMetadata>() is null && e.Metadata.GetMetadata<Foyer.Host.Home.NoHomeAttribute>() is null && !e.RoutePattern.RawText!.Contains("{unimplemented", StringComparison.Ordinal) && !StaticFile().IsMatch(e.RoutePattern.RawText!) && !e.RoutePattern.RawText!.TrimStart('/').StartsWith("mcp", StringComparison.Ordinal))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"]).Where(v => v is not ("HEAD" or "OPTIONS") && (v != "POST" || e.Metadata.GetMetadata<ComponentTypeMetadata>() is not { Type: var page } || TakesAForm(page))).Select(v => new Address(v, NameOf(e), PartOf(NameOf(e)), e)))
            .GroupBy(a => a.Name).Select(g => g.First()).OrderBy(a => a.Name, StringComparer.Ordinal)];
        matchers = [.. All.Select(a => (a.Verb, a.Name, new TemplateMatcher(TemplateParser.Parse(a.Route.TrimStart('/')), []), RoutePrecedence.ComputeInbound(TemplateParser.Parse(a.Route.TrimStart('/')))))];
        listening = DiagnosticListener.AllListeners.Subscribe(new Matches(this));
    }

    /// <summary>A page takes a post only when it has a form of its own in it.</summary>
    private static bool TakesAForm(Type page) => page.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Any(p => p.GetCustomAttribute<SupplyParameterFromFormAttribute>() is not null);

    private static string NameOf(RouteEndpoint e) => "/" + e.RoutePattern.RawText!.TrimStart('/');

    private static string PartOf(string path) => MadeUpHome.Parts.FirstOrDefault(p => path == "/" + p || path.StartsWith($"/{p}/", StringComparison.OrdinalIgnoreCase) || path.StartsWith($"/{p}?", StringComparison.OrdinalIgnoreCase)) ?? "foyer";

    /// <summary>A browser whose requests are told from Foyer's own to itself.</summary>
    public HttpClient Known(HttpClient browser)
    {
        browser.DefaultRequestHeaders.Add(AskedBy, me);
        return browser;
    }

    /// <summary>Each address with what it has places for: an id by its name, a day, and the rest as a link had it.</summary>
    public IEnumerable<Ask> Of(Address address, int nth)
    {
        var page = address.Page;
        var ids = new List<(string Name, string Table)>();
        foreach (var place in address.Endpoint.RoutePattern.Parameters)
        {
            if (TableOf(address, place.Name, page) is { Length: > 0 } table) ids.Add((place.Name, table));
        }

        var questions = page is not null ? Questions(page).ToList() : [];
        foreach (var (name, type) in questions) if (TableOf(address, name, page, type) is { Length: > 0 } table) ids.Add(("?" + name, table));
        var picked = own.Pick(ids, nth);
        var path = Place().Replace(address.Route, m =>
        {
            var name = m.Groups[1].Value.TrimStart('*').Split(':', '=', '?')[0];
            if (picked.TryGetValue(name, out var id)) return Ask.Marked(id);
            // As a link had it, to here or to what this is a piece of.
            var before = address.Route[..(m.Index + m.Length)];
            foreach (var route in values.Keys.Where(k => k.StartsWith(before, StringComparison.OrdinalIgnoreCase) && k.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase)))
                if (values[route].Distinct().ElementAtOrDefault(nth) is { } one) return address.Part == "feeding" && m.Value.Contains(":int", StringComparison.Ordinal) ? Ask.Marked(one) : one;
            if (m.Value.Contains(":bool", StringComparison.Ordinal)) return "true";
            if (m.Value.Contains(":int", StringComparison.Ordinal) && name == "index") return "0";
            if (name is "due" or "from") return Today;
            return name.ToUpperInvariant() is var n && (n.Contains("DATE", StringComparison.Ordinal) || n.Contains("DAY", StringComparison.Ordinal) || n.Contains("WEEK", StringComparison.Ordinal) || n.Contains("NIGHT", StringComparison.Ordinal)) ? Today : n.Contains("PART", StringComparison.Ordinal) ? "mise" : m.Value.Contains("guid", StringComparison.Ordinal) ? Guid.NewGuid().ToString() : "1";
        });
        if (address.Verb == "GET")
        {
            yield return new(address.Name, "GET", path);
            // What it may be asked besides, each by itself.
            foreach (var (name, _) in questions) if (picked.TryGetValue("?" + name, out var id)) yield return new(address.Name, "GET", $"{path}?{name}={Ask.Marked(id)}");
        }
        else
        {
            // No page had this form, so it's made from what its handler takes.
            var fields = new List<string>();
            foreach (var (name, type) in Takes(address))
            {
                var table = TableOf(address, name, null, type);
                if (!string.IsNullOrEmpty(table) && own.Pick([(name, table)], nth).TryGetValue(name, out var id)) fields.Add($"{name}={Ask.Marked(id)}");
                else fields.Add($"{name}={(type == typeof(bool) || type == typeof(bool?) ? "true" : Regex.IsMatch(name, "date|day|week|from|until|on$", RegexOptions.IgnoreCase) ? Today : type == typeof(string) ? "Made+up" : "1")}");
            }

            yield return new(address.Name, address.Verb, path, string.Join('&', fields), "application/x-www-form-urlencoded");
        }
    }

    private static string Today => DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private string? TableOf(Address address, string name, Type? page, Type? type = null)
    {
        type ??= page?.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.PropertyType;
        if (type is not null && (Nullable.GetUnderlyingType(type.GetElementType() ?? type) ?? type.GetElementType() ?? type) is var one && one != typeof(string) && one != typeof(Guid) && (one != typeof(int) || address.Part != "feeding")) return null;
        if (!name.Equals("id", StringComparison.OrdinalIgnoreCase))
        {
            var of = own.TableOf(address.Part, name);
            // A change of a what-if's isn't one of what was done.
            return address.Route.Contains("/whatif/", StringComparison.Ordinal) && name == "change" ? own.TableOf(address.Part, "scenario_change") : of;
        }

        // /recipes/{id}, /plan/entries/{id}/move, /bank-feeds/accounts/{id}
        foreach (Match before in Regex.Matches(address.Route, @"((?:/[\w-]+)+)(?=/\{[iI]d\b)")) if (own.TableOf(address.Part, before.Groups[1].Value.Trim('/').Replace('/', '_')) is { Length: > 0 } table) return table;
        return address.Route.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(s => !s.StartsWith('{')).Reverse().Select(s => own.TableOf(address.Part, s)).FirstOrDefault(t => !string.IsNullOrEmpty(t));
    }

    private static IEnumerable<(string Name, Type Type)> Questions(Type page)
    {
        for (var type = page; type is not null; type = type.BaseType)
            foreach (var p in type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (p.GetCustomAttribute<SupplyParameterFromQueryAttribute>() is { } from) yield return (from.Name ?? p.Name, p.PropertyType);
    }

    private static IEnumerable<(string Name, Type Type)> Takes(Address address)
    {
        foreach (var p in address.Endpoint.Metadata.GetMetadata<MethodInfo>()?.GetParameters() ?? [])
        {
            if (p.GetCustomAttribute<FromFormAttribute>() is not { } form) continue;
            if (p.ParameterType == typeof(string) || p.ParameterType.IsValueType || p.ParameterType.IsArray) yield return (form.Name ?? p.Name!, p.ParameterType.IsArray ? p.ParameterType.GetElementType()! : p.ParameterType);
            else if (p.ParameterType != typeof(IFormCollection)) foreach (var of in p.ParameterType.GetProperties()) yield return (of.GetCustomAttribute<FromFormAttribute>()?.Name ?? of.Name, of.PropertyType);
        }
    }

    /// <summary>What a page leads to and posts. Of much that's alike, such as a link for each of a hundred, a few.</summary>
    public void Read(string from, string page)
    {
        foreach (Match link in Link().Matches(page)) Add(from, WebUtility.HtmlDecode(link.Groups[1].Value), Links, null, "GET");
        foreach (Match form in Form().Matches(page))
        {
            var (open, inside) = (form.Groups[1].Value, form.Groups[2].Value);
            var posts = Attribute(open, "method")?.Equals("post", StringComparison.OrdinalIgnoreCase) == true;
            var fields = Fields(inside).ToList();
            var to = Attribute(open, "action") is { Length: > 0 } action ? action : from;
            if (posts) Add(from, to, Forms, fields, "POST");
            else Add(from, to.Split('?')[0] + "?" + string.Join('&', fields.Select(f => $"{Uri.EscapeDataString(f.Name)}={Uri.EscapeDataString(f.Value)}")), Links, null, "GET");
            // A button may send the same somewhere else, or say something by being pressed.
            foreach (Match button in Button().Matches(inside))
            {
                var tag = button.Value;
                if (Attribute(tag, "formaction") is { } other) Add(from, other, Forms, fields, "POST");
                else if (posts && Attribute(tag, "name") is { Length: > 0 } name) Add(from, to, Forms, [.. fields.Where(f => f.Name != name), (name, Attribute(tag, "value") ?? "")], "POST");
            }
        }
    }

    private static IEnumerable<(string Name, string Value)> Fields(string form)
    {
        var chosen = new HashSet<string>();
        foreach (Match m in Field().Matches(form))
        {
            var tag = m.Value[..(m.Value.IndexOf('>', StringComparison.Ordinal) + 1)];
            if (Attribute(tag, "name") is not { Length: > 0 } name) continue;
            if (tag.StartsWith("<select", StringComparison.Ordinal))
            {
                var options = Option().Matches(m.Value).Select(o => o.Groups[1].Value).ToList();
                if ((options.FirstOrDefault(o => Regex.IsMatch(o, @"\bselected\b")) ?? options.FirstOrDefault(o => Attribute(o, "value") is { Length: > 0 }) ?? options.FirstOrDefault()) is { } option) yield return (name, Attribute(option, "value") ?? "");
            }
            else if (tag.StartsWith("<textarea", StringComparison.Ordinal)) yield return (name, WebUtility.HtmlDecode(m.Value[tag.Length..].Replace("</textarea>", "", StringComparison.Ordinal)).Trim());
            else
            {
                var type = Attribute(tag, "type") ?? "text";
                if (type is "submit" or "button" or "image" or "reset" or "file") continue;
                if (type is "radio" && !chosen.Add(name)) continue;
                var value = Attribute(tag, "value") ?? (type is "checkbox" ? "on" : "");
                // An empty field is filled, as somebody would before sending it.
                yield return (name, value.Length > 0 || type == "hidden" ? value : type switch { "date" => Today, "number" => Attribute(tag, "min") is { Length: > 0 } min ? min : "1", "time" => "18:00", "email" => "made-up@example.com", "url" => "https://made-up.example/a", "text" or "search" => "Made up", _ => "" });
            }
        }
    }

    private static string? Attribute(string tag, string name) => Regex.Match(tag, $"""\s{name}=(?:"([^"]*)"|'([^']*)'|([^\s>]+))""") is { Success: true } m ? WebUtility.HtmlDecode(m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value) : null;

    private void Add(string from, string to, ConcurrentQueue<Ask> into, List<(string Name, string Value)>? fields, string verb)
    {
        if (to.StartsWith("http", StringComparison.OrdinalIgnoreCase) || to.StartsWith("//", StringComparison.Ordinal) || to.StartsWith("mailto:", StringComparison.Ordinal) || to.StartsWith("tel:", StringComparison.Ordinal) || to.StartsWith('#') || to.StartsWith("data:", StringComparison.Ordinal)) return;
        to = to.Split('#')[0];
        if (!to.StartsWith('/')) to = (to.StartsWith('?') || to.Length == 0 ? from.Split('?')[0] : from.Split('?')[0][..(from.Split('?')[0].LastIndexOf('/') + 1)]) + to;
        if (StaticFile().IsMatch(to.Split('?')[0]) || to.StartsWith("/auth/", StringComparison.Ordinal)) return;
        var part = PartOf(to);
        var path = Marked(part, to);
        var body = fields is null ? null : string.Join('&', fields.Select(f => f.Name + "=" + Uri.EscapeDataString(f.Value)).Select(f => Marked(part, "&" + f)[1..]));
        // What's alike: the same address, whatever's asked about. Again when it's asked with something it wasn't asked with yet, and not for every mixture of them.
        var at = verb + " " + Figures().Replace(path.Split('?')[0], "#");
        var isNew = false;
        foreach (Match q in Question().Matches(path + "&" + body)) isNew |= seen.TryAdd($"{at}?{q.Groups[1].Value}", 1);
        if (seen.AddOrUpdate(at, 1, (_, n) => n + 1) > 2 && !isNew) return;
        into.Enqueue(new(NameFor(verb, path) ?? at, verb, path, body, "application/x-www-form-urlencoded"));
    }

    /// <summary>The endpoint a link leads to, by its pattern: of those that fit, the one that says most.</summary>
    private string? NameFor(string verb, string path)
    {
        var at = new PathString(Uri.UnescapeDataString(path.Split('?')[0]));
        return matchers.Where(m => m.Verb == verb && m.Matcher.TryMatch(at, [])).OrderBy(m => m.Order).Select(m => m.Name).FirstOrDefault();
    }

    private string Marked(string part, string text)
    {
        text = Ask.Mark(text, own, same);
        // Feeding's ids are numbers: those in an address, and those asked under a name that's of something it keeps.
        if (part != "feeding") return text;
        text = Regex.Replace(text, @"(?<=/)\d{1,7}(?=[/?]|$)", m => Ask.Marked(m.Value));
        return Regex.Replace(text, @"(?<=[?&]([\w.]+)=)\d{1,7}(?=&|$)", m => Regex.Match(text[..m.Index], @"([\w]+)=$").Groups[1].Value is var name && (name.Equals("id", StringComparison.OrdinalIgnoreCase) || name is "of" or "edit" || !string.IsNullOrEmpty(own.TableOf(part, name))) ? Ask.Marked(m.Value) : m.Value);
    }

    /// <summary>What a link had where the address has a place.</summary>
    private void Matched(HttpContext context)
    {
        if (context.Request.Headers[AskedBy] != me || context.GetEndpoint() is not RouteEndpoint at) return;
        Asked[$"{context.Request.Method} {NameOf(at)}"] = true;
        foreach (var (name, value) in context.Request.RouteValues) if (value is string said && !said.Contains('-', StringComparison.Ordinal)) values.GetOrAdd($"{NameOf(at)}/{name}", _ => []).Enqueue(said);
    }

    public void Dispose() => listening.Dispose();

    private sealed class Matches(Pages pages) : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
    {
        private const string Event = "Microsoft.AspNetCore.Routing.EndpointMatched";
        public void OnNext(DiagnosticListener value) { if (value.Name == "Microsoft.AspNetCore") value.Subscribe(this, (name, _, _) => name == Event); }
        public void OnNext(KeyValuePair<string, object?> value) { if (value.Value is HttpContext context) pages.Matched(context); }
        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }

    [GeneratedRegex(@"\.(css|js|mjs|png|svg|ico|woff2?|webmanifest|webp|jpg|txt|map|json)(\?|$)|^/?(_framework|_content|_assets|css|js|fonts|img|icons|lib)/|/_assets/|\{\*\*?\w*\}|^/?(signin-oidc|signout)")]
    private static partial Regex StaticFile();

    [GeneratedRegex(@"\{([^{}]*(?:\{[^{}]*\}[^{}]*)*)\}")]
    private static partial Regex Place();

    [GeneratedRegex("""\s(?:href|hx-get|src|data-src|data-href)="([^"]+)"|\shx-get='([^']+)'""")]
    private static partial Regex Link();

    [GeneratedRegex("(<form\\b[^>]*>)(.*?)</form>", RegexOptions.Singleline)]
    private static partial Regex Form();

    [GeneratedRegex("<input\\b[^>]*>|<select\\b.*?</select>|<textarea\\b.*?</textarea>", RegexOptions.Singleline)]
    private static partial Regex Field();

    [GeneratedRegex("(<option\\b[^>]*>)")]
    private static partial Regex Option();

    [GeneratedRegex("<button\\b[^>]*>|<input\\b[^>]*type=\"submit\"[^>]*>")]
    private static partial Regex Button();

    [GeneratedRegex("«[^»]*»|\\d+")]
    private static partial Regex Figures();

    [GeneratedRegex("[?&]([^=&]+)=")]
    private static partial Regex Question();
}
