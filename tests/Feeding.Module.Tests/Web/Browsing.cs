using System.Net;
using System.Text.RegularExpressions;

namespace Feeding.Module.Tests.Web;

/// <summary>Pages as a browser without JavaScript uses them, and as htmx does.</summary>
internal static partial class Browsing
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<string> PageAsync(this HttpClient browser, string path)
    {
        using var answer = await browser.GetAsync(path, Ct);
        var html = await answer.Content.ReadAsStringAsync(Ct);
        Assert.True(answer.StatusCode == HttpStatusCode.OK, $"{path}: {(int)answer.StatusCode} {html}");
        return html;
    }

    /// <summary>Asks as htmx does for a piece of <paramref name="page"/>.</summary>
    public static Task<HttpResponseMessage> PieceAsync(this HttpClient browser, HttpMethod method, string path, string page, IEnumerable<KeyValuePair<string, string>>? form = null) =>
        browser.SendAsync(new HttpRequestMessage(method, path)
        {
            Headers = { { "HX-Request", "true" }, { "HX-Current-URL", new Uri(browser.BaseAddress!, page).ToString() } },
            Content = form is null ? null : new FormUrlEncodedContent(form),
        }, Ct);

    /// <summary>Sends the form in <paramref name="html"/> named <paramref name="name"/> with what it holds, changed as said. A null leaves a field out.</summary>
    public static async Task<HttpResponseMessage> SubmitAsync(this HttpClient browser, string html, string name, params (string Field, string? Value)[] changes)
    {
        var (action, fields) = Form(html, name, changes);
        return await browser.PostAsync(action, new FormUrlEncodedContent(fields), Ct);
    }

    public static (string Action, Dictionary<string, string> Fields) Form(string html, string name, params (string Field, string? Value)[] changes)
    {
        var form = Forms().Matches(html).FirstOrDefault(f => f.Value.Contains($"value=\"{name}\"", StringComparison.Ordinal)) ?? throw new Xunit.Sdk.XunitException($"No form called {name} in: {html}");
        var fields = new Dictionary<string, string>();
        foreach (Match input in Inputs().Matches(form.Value))
        {
            var (key, type) = (Attribute(input.Value, "name"), Attribute(input.Value, "type"));
            if (key is null || (type is "checkbox" or "radio" && !input.Value.Contains(" checked", StringComparison.Ordinal))) continue;
            var value = Attribute(input.Value, "value") ?? "";
            // Several ticked boxes of one name are sent together.
            fields[key] = key.EndsWith("_ids", StringComparison.Ordinal) && fields.TryGetValue(key, out var others) ? $"{others},{value}" : value;
        }

        foreach (Match area in Areas().Matches(form.Value)) fields[Attribute(area.Value, "name")!] = WebUtility.HtmlDecode(area.Groups[1].Value);
        foreach (var (field, value) in changes)
        {
            if (value is null) fields.Remove(field); else fields[field] = value;
        }

        return (Attribute(form.Value[..form.Value.IndexOf('>')], "action")!, fields);
    }

    /// <summary>The words of a page, without its tags.</summary>
    /// <summary>The page itself, without what's round every page.</summary>
    public static string Inside(string html) => html[Math.Max(0, html.IndexOf("<main", StringComparison.Ordinal))..];

    public static string Words(string html) => WebUtility.HtmlDecode(Spaces().Replace(Tags().Replace(html, " "), " "));

    private static string? Attribute(string tag, string name) => Regex.Match(tag, $"\\s{name}=\"([^\"]*)\"") is { Success: true } m ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;

    [GeneratedRegex("<form.*?</form>", RegexOptions.Singleline)] private static partial Regex Forms();
    [GeneratedRegex("<textarea[^>]*>(.*?)</textarea>", RegexOptions.Singleline)] private static partial Regex Areas();
    [GeneratedRegex("<input[^>]*>")] private static partial Regex Inputs();
    [GeneratedRegex("<[^>]*>")] private static partial Regex Tags();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
