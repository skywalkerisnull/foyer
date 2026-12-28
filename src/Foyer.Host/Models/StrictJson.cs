using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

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

    public static T? Read<T>(string text) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(Unfenced(text.Trim()), Options);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Some write it as they would in a conversation, between fences. With anything else around it, it isn't JSON.</summary>
    private static string Unfenced(string text) =>
        text.StartsWith("```", StringComparison.Ordinal) && text.EndsWith("```", StringComparison.Ordinal) && text.IndexOf('\n', StringComparison.Ordinal) is > 0 and var line && line < text.Length - 3 && text[3..line].Trim() is "" or "json" ? text[(line + 1)..^3] : text;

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
