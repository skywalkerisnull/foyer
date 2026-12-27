using Feeding.Contracts.V1;
using System.Net;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;

namespace Feeding.Module.Tests.Api;

/// <summary>The API as an app uses it: JSON, in the shapes the contracts give.</summary>
internal static class Rest
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<T> SendAsync<T>(this HttpClient api, HttpMethod method, string path, IMessage? body = null) where T : IMessage<T>, new()
    {
        using var answer = await RawAsync(api, method, path, body);
        var text = await answer.Content.ReadAsStringAsync(Ct);
        Assert.True(answer.IsSuccessStatusCode, $"{method} {path}: {(int)answer.StatusCode} {text}");
        return JsonParser.Default.Parse<T>(text);
    }

    public static Task<T> GetAsync<T>(this HttpClient api, string path) where T : IMessage<T>, new() => api.SendAsync<T>(HttpMethod.Get, path);
    public static Task<T> PostAsync<T>(this HttpClient api, string path, IMessage? body = null) where T : IMessage<T>, new() => api.SendAsync<T>(HttpMethod.Post, path, body);
    public static Task<T> PutAsync<T>(this HttpClient api, string path, IMessage body) where T : IMessage<T>, new() => api.SendAsync<T>(HttpMethod.Put, path, body);

    public static async Task<HttpStatusCode> StatusAsync(this HttpClient api, HttpMethod method, string path, IMessage? body = null)
    {
        using var answer = await RawAsync(api, method, path, body);
        return answer.StatusCode;
    }

    /// <summary>The message a refused request gives for each field.</summary>
    public static async Task<Dictionary<string, string>> RefusedAsync(this HttpClient api, HttpMethod method, string path, IMessage? body = null)
    {
        using var answer = await RawAsync(api, method, path, body);
        var text = await answer.Content.ReadAsStringAsync(Ct);
        Assert.True(answer.StatusCode == HttpStatusCode.BadRequest, $"{method} {path}: {(int)answer.StatusCode} {text}");
        using var json = JsonDocument.Parse(text);
        return json.RootElement.GetProperty("details").EnumerateArray().SelectMany(d => d.GetProperty("fieldViolations").EnumerateArray())
            .ToDictionary(v => v.GetProperty("field").GetString()!, v => v.GetProperty("description").GetString()!);
    }

    private static Task<HttpResponseMessage> RawAsync(HttpClient api, HttpMethod method, string path, IMessage? body) => api.SendAsync(new HttpRequestMessage(method, "feeding/v1/" + path)
    {
        Content = body is null ? null : new StringContent(JsonFormatter.Default.Format(body), Encoding.UTF8, "application/json"),
    }, Ct);

    /// <summary>That long ago, to the second.</summary>
    public static Timestamp Ago(double hours)
    {
        var at = DateTime.UtcNow.AddHours(-hours);
        return Timestamp.FromDateTime(at.AddTicks(-(at.Ticks % TimeSpan.TicksPerSecond)));
    }

    public static Timestamp At(string utc) => Timestamp.FromDateTimeOffset(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture));
    public static string NewId() => Guid.NewGuid().ToString();

    /// <summary>A food to test with: an ingredient, or a dish when it's made from others.</summary>
    public static Task<Food> FoodAsync(this HttpClient api, string name, bool allergen = false, params int[] from) =>
        api.PostAsync<Food>("foods", new Food { Name = name, Tier = from.Length > 0 ? FoodTier.Food : FoodTier.Ingredient, Allergen = allergen, MadeFrom = { from } });
}
