using System.Net;
using System.Text.RegularExpressions;
using Prospera.Server.Web;

namespace Prospera.IntegrationTests;

/// <summary>Uses the pages as a browser without scripts would.</summary>
internal static partial class Pages
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The page's HTML with its entities decoded. It must be a success.</summary>
    public static async Task<string> ReadPageAsync(this HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {url}: {(int)response.StatusCode} {response.Headers.Location}");
        return await response.ReadHtmlAsync();
    }

    public static async Task<string> ReadHtmlAsync(this HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));

    /// <summary>
    /// Opens a page and sends its form with this action, with the form's hidden fields (antiforgery token, version) and the
    /// fields given. A form that opens in a panel isn't on the page: it is at its own address, with the page's query.
    /// </summary>
    public static async Task<HttpResponseMessage> SendFormAsync(this HttpClient client, string page, string action, params (string Name, string Value)[] fields) =>
        await client.SendAsync(FormRequest(await client.ReadFormPageAsync(page, action), action, fields), Ct);

    private static async Task<string> ReadFormPageAsync(this HttpClient client, string page, string action)
    {
        var html = await client.ReadPageAsync(page);
        if (Form().Matches(html).Any(f => f.Groups["action"].Value.Split('?')[0] == action) || AppPages.PanelAt(action) is null) return html;
        return await client.ReadPageAsync(action + (page.IndexOf('?', StringComparison.Ordinal) is >= 0 and var query ? page[query..] : ""));
    }

    /// <summary>The same for a page already opened, however long ago.</summary>
    public static HttpRequestMessage FormRequest(string html, string action, params (string Name, string Value)[] fields)
    {
        var form = Form().Matches(html).SingleOrDefault(f => f.Groups["action"].Value.Split('?')[0] == action);
        Assert.True(form is not null, $"No single form posts to {action}.");
        var hidden = HiddenInput().Matches(form.Value).Select(i => (i.Groups["name"].Value, i.Groups["value"].Value));
        return new(HttpMethod.Post, form.Groups["action"].Value)
        {
            Content = new FormUrlEncodedContent(hidden.Concat(fields).Select(f => KeyValuePair.Create(f.Item1, f.Item2))),
        };
    }

    /// <summary>The page as another tab has it. Sent twice from the same one, a form is the same one still, and done once.</summary>
    public static string InAnotherTab(string html) => SentOnce().Replace(html, _ => $"name=\"{SentForms.Field}\" value=\"{Guid.NewGuid()}\"");

    [GeneratedRegex("name=\"sent_once\" value=\"[^\"]*\"")]
    private static partial Regex SentOnce();

    [GeneratedRegex("""<form [^>]*action="(?<action>[^"]*)".*?</form>""", RegexOptions.Singleline)]
    private static partial Regex Form();

    [GeneratedRegex("""<input type="hidden" name="(?<name>[^"]*)" value="(?<value>[^"]*)"[^>]*>""")]
    private static partial Regex HiddenInput();

    /// <summary>What a page says, without its tags and with single spaces.</summary>
    public static string Words(string html) => Spaces().Replace(Tags().Replace(html, " "), " ").Replace(" .", ".").Replace(" ,", ",");

    [GeneratedRegex("<[^>]*>")] private static partial Regex Tags();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
