using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Foyer.Host.Lumen;

namespace Foyer.Host.Models;

/// <summary>A model's JSON, as just what was asked for or nothing. Not every model can be held to a schema, so what comes back is checked whatever was promised.</summary>
internal static class StrictJson
{
    // Strict: no name it doesn't have, none twice, none in other letters, nothing required left out, no null where there can't be one, and no number as text.
    private static readonly JsonSerializerOptions Options = new(JsonSerializerOptions.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new ExactEnums() }, TypeInfoResolver = new DefaultJsonTypeInfoResolver(), MaxDepth = 32,
    };

    private static readonly JsonSchemaExporterOptions Schemas = new() { TreatNullObliviousAsNonNullable = true, TransformSchemaNode = Named };

    public static string SchemaOf<T>() => Options.GetJsonSchemaAsNode(typeof(T), Schemas).ToJsonString();

    /// <summary>
    /// Refuses a type that an answer couldn't be held to, whatever came back: one that isn't an object, a list or a dictionary, one with something in it that could be anything, and one where there's
    /// no telling whether a null may be there. C# doesn't keep that for a type argument: a <c>Box&lt;string&gt;</c> is the same type as a <c>Box&lt;string?&gt;</c>.
    /// </summary>
    public static void CheckCanAsk<T>()
    {
        if (Faults.GetOrAdd(typeof(T), FaultOf) is { } fault) throw new ArgumentException($"{typeof(T).Name} can't be asked for: {fault}");
    }

    private static readonly ConcurrentDictionary<Type, string?> Faults = new();

    private static string? FaultOf(Type root)
    {
        var seen = new HashSet<Type>();
        return Options.GetTypeInfo(root).Kind == JsonTypeInfoKind.None ? "it isn't an object. For text, ask without a type." : In(root, null, root.Name);

        string? In(Type type, NullabilityInfo? can, string at)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            var info = Options.GetTypeInfo(type);
            if (info.ElementType is { } element)
            {
                var its = can?.ElementType ?? can?.GenericTypeArguments.LastOrDefault();
                if (!element.IsValueType && (its is null || its.Type != element || its.ReadState == NullabilityState.Unknown)) return $"there's no telling whether what's in {at} may be null. Make it a property of a record.";
                return In(element, its?.Type == element ? its : null, at);
            }

            if (info.Kind != JsonTypeInfoKind.Object)
            {
                return typeof(JsonNode).IsAssignableFrom(type) || !type.IsEnum && Options.GetJsonSchemaAsNode(type, Schemas).GetValueKind() == JsonValueKind.True ? $"{at} could be anything." : null;
            }

            if (type.IsGenericType && type.GetGenericArguments().Any(a => !a.IsValueType)) return $"there's no telling whether what's in {at} may be null. Use a record that isn't generic.";
            if (!seen.Add(type)) return null;
            foreach (var property in info.Properties)
            {
                var its = property.AttributeProvider is PropertyInfo of ? new NullabilityInfoContext().Create(of) : null;
                if (!property.PropertyType.IsValueType && its?.ReadState is null or NullabilityState.Unknown) return $"there's no telling whether {at}.{property.Name} may be null.";
                if (In(property.PropertyType, its, $"{at}.{property.Name}") is { } fault) return fault;
            }

            return null;
        }
    }

    public static T? Read<T>(string text) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(text, Options) is { } read && JsonNode.Parse(text) is { } node && Holds(node, Options.GetTypeInfo(typeof(T)), null) ? read : null;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Does something to every word in it, once it has been read: a name with a quote in it, put back in the text, would end the word early. Null when it isn't JSON.</summary>
    public static string? Each(string text, Func<string, string> change)
    {
        var same = false;
        var walked = Outgoing.Json(Unfenced(text.Trim())) is { } node ? Walk(node) : null;
        return same ? null : walked?.ToJsonString();

        JsonNode? Walk(JsonNode? of)
        {
            switch (of)
            {
                case JsonObject o:
                    var made = new JsonObject();
                    // Two that have become one: there's no telling which was meant.
                    foreach (var (key, value) in o)
                    {
                        if (!made.TryAdd(change(key), Walk(value))) same = true;
                    }


                    return made;
                case JsonArray a: return new JsonArray([.. a.Select(Walk)]);
                default: return of?.GetValueKind() == JsonValueKind.String ? JsonValue.Create(change(of.GetValue<string>())) : of?.DeepClone();
            }
        }
    }

    /// <summary>
    /// What reading it as one doesn't notice: a null in a list or a dictionary that can't hold one, and a number too big to be one, which is read as infinite.
    /// </summary>
    /// <param name="can">What's known of whether it, and what's in it, may be null.</param>
    private static bool Holds(JsonNode of, JsonTypeInfo type, NullabilityInfo? can)
    {
        switch (of)
        {
            case JsonObject o when type.Kind == JsonTypeInfoKind.Object:
                return o.All(p => p.Value is null || type.Properties.FirstOrDefault(t => t.Name == p.Key) is not { } property
                    || Holds(p.Value, Options.GetTypeInfo(property.PropertyType), property.AttributeProvider is PropertyInfo its ? new NullabilityInfoContext().Create(its) : null));
            case JsonObject o when type.ElementType is { } element: return o.All(p => In(p.Value, element));
            case JsonArray a when type.ElementType is { } element: return a.All(v => In(v, element));
            case JsonObject o: return o.All(p => p.Value is null || Holds(p.Value, type, null));
            case JsonArray a: return a.All(v => v is null || Holds(v, type, null));
            default: return of.GetValueKind() != JsonValueKind.Number || IsFinite(of.ToJsonString(), Nullable.GetUnderlyingType(type.Type) ?? type.Type);
        }

        bool In(JsonNode? one, Type element)
        {
            var its = can?.ElementType ?? can?.GenericTypeArguments.LastOrDefault();
            return one is null ? Nullable.GetUnderlyingType(element) is not null || its?.ReadState == NullabilityState.Nullable : Holds(one, Options.GetTypeInfo(element), its);
        }
    }

    private static bool IsFinite(string number, Type type) => double.IsFinite(double.Parse(number, CultureInfo.InvariantCulture))
        && (type != typeof(float) || float.IsFinite(float.Parse(number, CultureInfo.InvariantCulture))) && (type != typeof(Half) || Half.IsFinite(Half.Parse(number, CultureInfo.InvariantCulture)));

    /// <summary>Some write it as they would in a conversation, between fences. With anything else around it, it isn't JSON.</summary>
    private static string Unfenced(string text) =>
        text.StartsWith("```", StringComparison.Ordinal) && text.EndsWith("```", StringComparison.Ordinal) && text.IndexOf('\n', StringComparison.Ordinal) is > 0 and var line && line < text.Length - 3 && text[3..line].Trim() is "" or "json" ? text[(line + 1)..^3].Trim() : text;

    /// <summary>The values an enum has, which a converter of our own keeps the schema from knowing.</summary>
    private static JsonNode Named(JsonSchemaExporterContext context, JsonNode schema)
    {
        var type = Nullable.GetUnderlyingType(context.TypeInfo.Type) ?? context.TypeInfo.Type;
        if (!type.IsEnum) return schema;
        var values = new JsonArray([.. Enum.GetNames(type).Select(n => (JsonNode)n)]);
        if (type != context.TypeInfo.Type) values.Add(null);
        return new JsonObject { ["enum"] = values };
    }

    /// <summary>By name, and only as it's written: not in other letters, not several at once, and not by number.</summary>
    private sealed class ExactEnums : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;
        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) => (JsonConverter)Activator.CreateInstance(typeof(Exact<>).MakeGenericType(typeToConvert))!;

        private sealed class Exact<T> : JsonConverter<T> where T : struct, Enum
        {
            private static readonly Dictionary<string, T> Values = Enum.GetNames<T>().ToDictionary(n => n, Enum.Parse<T>, StringComparer.Ordinal);

            public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
                reader.TokenType == JsonTokenType.String && Values.TryGetValue(reader.GetString()!, out var value) ? value : throw new JsonException();

            public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
        }
    }
}
