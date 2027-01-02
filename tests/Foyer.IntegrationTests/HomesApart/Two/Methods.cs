using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Google.Protobuf.Reflection;
using Grpc.AspNetCore.Server;
using Grpc.Core;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>Every method of the API, from the protos Foyer itself serves, with something to ask each: what the first home's own answers had in such a field, and failing that what its type takes.</summary>
public sealed class Methods
{
    public sealed record Method(MethodDescriptor Proto, string Part, string Verb, string Route, Google.Api.HttpRule Rule)
    {
        public string Name => $"{Proto.Service.Name}.{Proto.Name}";
        public bool OnlyLooks => Verb == "GET";
    }

    private readonly Own own;
    private readonly ConcurrentDictionary<string, JsonNode> examples = [];
    private readonly ConcurrentDictionary<string, string> words = [];
    private readonly SortedSet<string> unknown = new(StringComparer.Ordinal);

    public IReadOnlyList<Method> All { get; }

    /// <summary>Names of ids that nothing says what they're of.</summary>
    public IReadOnlyCollection<string> Unknown => unknown;

    public Methods(Arrangement foyer, Own own)
    {
        this.own = own;
        All = [.. foyer.Front.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<GrpcMethodMetadata>() is not null && e.Metadata.GetMetadata<HttpMethodMetadata>() is not null && !e.RoutePattern.RawText!.Contains(e.Metadata.GetMetadata<GrpcMethodMetadata>()!.Method.ServiceName, StringComparison.Ordinal))
            .Select(e => Of(e, e.Metadata.GetMetadata<GrpcMethodMetadata>()!)).OrderBy(m => m.Route, StringComparer.Ordinal).ThenBy(m => m.Verb, StringComparer.Ordinal)];
    }

    private static Method Of(RouteEndpoint at, GrpcMethodMetadata of)
    {
        var service = of.ServiceType;
        while (service.GetCustomAttribute<BindServiceMethodAttribute>(false) is null) service = service.BaseType!;
        var proto = ((Google.Protobuf.Reflection.ServiceDescriptor)service.DeclaringType!.GetProperty("Descriptor", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!).FindMethodByName(of.Method.Name);
        var rule = proto.GetOptions().GetExtension(Google.Api.AnnotationsExtensions.Http);
        var route = "/" + at.RoutePattern.RawText!.TrimStart('/');
        var part = MadeUpHome.Parts.FirstOrDefault(p => route.StartsWith($"/{p}/", StringComparison.Ordinal)) ?? "foyer";
        return new(proto, part, at.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods[0], route, rule);
    }

    /// <summary>Remembers what was in an answer: a whole message by its type, and a word by its field's name.</summary>
    public void Learn(Method from, string answer)
    {
        JsonNode? said;
        try { said = JsonNode.Parse(answer); } catch (JsonException) { return; }
        if (from.Rule.ResponseBody.Length > 0) Walk(from.Part, from.Proto.OutputType.FindFieldByName(from.Rule.ResponseBody), said);
        else Walk(from.Part, from.Proto.OutputType, said);
    }

    private void Walk(string part, MessageDescriptor type, JsonNode? said)
    {
        if (said is not JsonObject all || type.FullName.StartsWith("google.protobuf", StringComparison.Ordinal)) return;
        foreach (var field in type.Fields.InDeclarationOrder()) if (all[field.JsonName] is { } value) Walk(part, field, value);
        // The fullest of its type is the best example of one.
        examples.AddOrUpdate(type.FullName, _ => all.DeepClone(), (_, before) => before.AsObject().Count >= all.Count ? before : all.DeepClone());
    }

    private void Walk(string part, FieldDescriptor field, JsonNode? said)
    {
        if (field.IsMap || said is null) return;
        if (said is JsonArray many)
        {
            for (var i = 0; i < many.Count; i++)
            {
                if (field.FieldType == FieldType.Message) Walk(part, field.MessageType, many[i]);
                else if (many[i] is { } one && Word(part, field, one) is var held && !ReferenceEquals(held, one)) many[i] = held;
            }
        }
        else if (field.FieldType == FieldType.Message) Walk(part, field.MessageType, said);
        else if (Word(part, field, said) is var word && !ReferenceEquals(word, said)) said.ReplaceWith(word);
        else if (field.FieldType == FieldType.String && $"{said}" is { Length: > 0 and < 200 } text) words.TryAdd($"{part}/{field.Name}", text);
    }

    /// <summary>An id is marked as one.</summary>
    private JsonNode Word(string part, FieldDescriptor field, JsonNode said)
    {
        var text = $"{said}";
        if (!IsId(field) || text.Length == 0 || text == "0") return said;
        return Theirs.Id().IsMatch(text) ? own.Has(text) ? JsonValue.Create(Ask.Marked(text)) : said : part == "feeding" && !string.IsNullOrEmpty(TableOf(part, field, null)) ? JsonValue.Create(Ask.Marked(text)) : said;
    }

    private static bool IsId(FieldDescriptor field) => Regex.IsMatch(field.Name, "(^|_)ids?$") && field.FieldType is FieldType.String or FieldType.Int32 or FieldType.Int64;

    /// <summary>A plain "id" is of what its message is, and in a request of what its address says: /recipes/{id}.</summary>
    private string? TableOf(string part, FieldDescriptor field, Method? method)
    {
        if (field.Name is not ("id" or "ids")) return own.TableOf(part, field.Name);
        if (method is null || field.ContainingType != method.Proto.InputType) return own.TableOf(part, field.ContainingType.Name);
        return Regex.Match(method.Route, @"([\w-]+)/\{id[}=]") is { Success: true } at ? own.TableOf(part, at.Groups[1].Value)
            : own.TableOf(part, Regex.Match(method.Route, @"/v1/([\w-]+)").Groups[1].Value);
    }

    /// <summary>What to ask it: with the ids it must have, then each it may have by itself, and each way where there's a choice of them.</summary>
    public IEnumerable<Ask> For(Method method, int nth)
    {
        var all = method.Proto.InputType.Fields.InDeclarationOrder();
        var body = method.Rule.Body;
        var ways = method.Proto.InputType.Oneofs.Where(o => !o.IsSynthetic).SelectMany(o => o.Fields.Skip(1)).Select(f => f.Name).Prepend("");
        foreach (var way in ways) yield return Made(method, nth, f => body.Length > 0 || f.Name == way, way);
        // A time that has to be said, with all it may be narrowed by.
        if (body.Length == 0 && all.Any(f => IsTime(f)) && all.Any(IsId)) yield return Made(method, nth, f => IsTime(f) || (IsId(f) && f.RealContainingOneof is null), "");
        // What a question that only looks may be narrowed by.
        if (body.Length == 0) foreach (var field in all.Where(f => IsId(f) && !InRoute(method, f.Name) && f.RealContainingOneof is null)) yield return Made(method, nth, f => f == field, field.Name);
    }

    private static bool IsTime(FieldDescriptor f) => f.Name is "from" or "to" or "date" or "year" or "month" or "since" or "until" or "day" or "week" || Regex.IsMatch(f.Name, "_(date|week|day)$");

    private static bool InRoute(Method method, string path) => Regex.IsMatch(method.Route, $@"\{{{Regex.Escape(path)}[}}=]");

    private Ask Made(Method method, int nth, Func<FieldDescriptor, bool> wanted, string way)
    {
        var ids = new List<(string Name, string Table)>();
        var type = method.Proto.InputType;
        Collect(type, "", 0);
        var picked = own.Pick(ids, nth);
        var said = Fill(type, "", 0);
        var path = Regex.Replace(method.Route, @"\{([^}=]+)[^}]*\}", m =>
        {
            JsonNode? at = said;
            var steps = m.Groups[1].Value.Split('.');
            var of = type;
            foreach (var (step, i) in steps.Select((s, i) => (s, i)))
            {
                var field = of.FindFieldByName(step);
                var holder = (at as JsonObject)!;
                at = holder[field.JsonName];
                if (i < steps.Length - 1) of = field.MessageType;
                else holder.Remove(field.JsonName);
            }

            return Escaped(at is null or JsonObject ? "1" : $"{at}");
        });
        var body = method.Rule.Body;
        JsonNode? inBody = body switch { "" => null, "*" => said, _ => said[type.FindFieldByName(body).JsonName]?.DeepClone() ?? new JsonObject() };
        if (body is not ("" or "*")) said.Remove(type.FindFieldByName(body).JsonName);
        if (body != "*")
            foreach (var (name, value) in Flat("", said)) path += $"{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}{name}={Escaped(value)}";
        return new(method.Name, method.Verb, path, inBody?.ToJsonString(Plain));

        bool Has(FieldDescriptor f, string at, int depth) => depth > 0 || InRoute(method, at + f.Name) || f.FieldType == FieldType.Message && method.Route.Contains($"{{{at}{f.Name}.", StringComparison.Ordinal)
            || (f.RealContainingOneof is { } one ? one.Fields.Any(o => o.Name == way) ? f.Name == way : one.Fields[0] == f && method.Rule.Body.Length > 0 : wanted(f) || (f.Name == "baby_id"));

        void Collect(MessageDescriptor of, string at, int depth)
        {
            foreach (var f in of.Fields.InDeclarationOrder().Where(f => Has(f, at, depth)))
            {
                if (IsId(f))
                {
                    if (TableOf(method.Part, f, depth == 0 ? method : null) is not { } table) unknown.Add($"{method.Name}: {at}{f.Name}");
                    else if (table.Length > 0) ids.Add((at + f.Name, table));
                }
                else if (f.FieldType == FieldType.Message && !f.IsMap && depth < 3 && !f.MessageType.FullName.StartsWith("google", StringComparison.Ordinal)) Collect(f.MessageType, at + f.Name + ".", depth + 1);
            }
        }

        JsonObject Fill(MessageDescriptor of, string at, int depth)
        {
            var into = new JsonObject();
            foreach (var f in of.Fields.InDeclarationOrder().Where(f => Has(f, at, depth)))
            {
                if (depth > 0 && f.RealContainingOneof is { } one && one.Fields[0] != f) continue;
                if (One(f, at, depth) is { } value) into[f.JsonName] = f.IsRepeated && value is not JsonArray ? new JsonArray(value) : value;
            }

            return into;
        }

        JsonNode? One(FieldDescriptor f, string at, int depth)
        {
            if (f.IsMap) return null;
            if (IsId(f)) return picked.TryGetValue(at + f.Name, out var id) ? Ask.Marked(id) : Known(f);
            if (f.FieldType == FieldType.Message)
            {
                var full = f.MessageType.FullName;
                if (full.EndsWith("Timestamp", StringComparison.Ordinal)) return DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                if (full.EndsWith("Duration", StringComparison.Ordinal)) return "60s";
                if (full == "google.type.Date") return new JsonObject { ["year"] = Today.Year, ["month"] = Today.Month, ["day"] = Today.Day };
                if (full.StartsWith("google", StringComparison.Ordinal)) return null;
                // One there is, as an app sends back what it was given, with the address's own id.
                if (examples.TryGetValue(full, out var example))
                {
                    var copy = example.DeepClone().AsObject();
                    if (f.MessageType.FindFieldByName("id") is { } its && picked.TryGetValue($"{at}{f.Name}.id", out var that)) copy[its.JsonName] = Ask.Marked(that);
                    return copy;
                }

                return depth < 3 ? Fill(f.MessageType, at + f.Name + ".", depth + 1) : null;
            }

            return f.FieldType switch
            {
                FieldType.Bool => false, FieldType.Bytes => Convert.ToBase64String([1, 2, 3]),
                FieldType.Enum => f.EnumType.Values.Skip(1).FirstOrDefault()?.Name ?? f.EnumType.Values[0].Name,
                FieldType.String => Known(f), FieldType.Double or FieldType.Float => 1.5, _ when f.Name == "year" => Today.Year, _ when f.Name == "month" => Today.Month, _ => 1,
            };
        }

        JsonNode Known(FieldDescriptor f) => f.FieldType != FieldType.String ? 1 : words.TryGetValue($"{method.Part}/{f.Name}", out var word) ? word : f.Name switch
        {
            _ when Regex.IsMatch(f.Name, "(^|_)(date|day|on|from|until|since|start|week|week_start|starts|due|to)$") => Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            _ when Regex.IsMatch(f.Name, "time$") => "18:00", _ when Regex.IsMatch(f.Name, "(url|address|endpoint)$") => "https://made-up.example/a", _ when Regex.IsMatch(f.Name, "(^|_)ids?$") => Guid.NewGuid().ToString(), _ => "Made up",
        };
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static IEnumerable<(string Name, string Value)> Flat(string at, JsonNode? said) => said switch
    {
        JsonObject all => all.SelectMany(f => Flat(at.Length == 0 ? f.Key : $"{at}.{f.Key}", f.Value)),
        JsonArray many => many.SelectMany(v => Flat(at, v)),
        null => [],
        _ => [(at, $"{said}")],
    };

    private static string Escaped(string value) => value.StartsWith('«') ? value : Uri.EscapeDataString(value).Replace("%C2%AB", "«", StringComparison.Ordinal).Replace("%C2%BB", "»", StringComparison.Ordinal);
}
