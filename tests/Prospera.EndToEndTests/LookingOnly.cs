using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Prospera.Server.Auth;

namespace Prospera.EndToEndTests;

/// <summary>Someone who may look at Prospera and change nothing (<c>prospera.change</c> taken away), against every page there is.</summary>
internal static class LookingOnly
{
    /// <summary>Links, forms and empty menus on these pages that such a person shouldn't be given, and pages they can't look at that aren't for changing.</summary>
    public static async Task<List<string>> OfferedWithoutPermissionAsync(this Scene scene, IReadOnlyList<string> addresses)
    {
        var page = await scene.Host.SignInAsync("looks", javaScript: false);
        var people = (await scene.Api.GetFromJsonAsync<JsonElement>("/v1/people")).GetProperty("people").EnumerateArray();
        var id = people.Single(p => p.GetProperty("name").GetString() == "looks").GetProperty("id").GetString();
        (await scene.Api.PatchAsJsonAsync($"/v1/people/{id}/access", new { changes = new Dictionary<string, bool> { [ProsperaPolicies.Change] = false } })).EnsureSuccessStatusCode();
        await Task.Delay(1200); // for as long as an answer about what someone may do is kept

        var changing = scene.Host.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.TrimStart('/').StartsWith("prospera/", StringComparison.Ordinal) == true)
            .Select(e => (Matcher: new TemplateMatcher(TemplateParser.Parse(e.RoutePattern.RawText!.TrimStart('/')), []), Order: (e.Order, RoutePrecedence.ComputeInbound(TemplateParser.Parse(e.RoutePattern.RawText!.TrimStart('/')))),
                Method: e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods, Changes: e.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => a.Policy == ProsperaPolicies.Change)))
            .OrderBy(e => e.Order).ToList();
        bool Changes(string address, string method) =>
            changing.FirstOrDefault(e => (e.Method is null or { Count: 0 } || e.Method.Contains(method)) && e.Matcher.TryMatch(address.Split('?', '#')[0], [])).Changes;

        var wrong = new List<string>();
        foreach (var address in addresses.Distinct())
        {
            var answer = await page.GotoAsync(scene.Host.BaseUrl + address);
            if (Changes(address, "GET"))
            {
                if (new Uri(page.Url).AbsolutePath != "/denied") wrong.Add($"looking only, {address}: it opens");
                continue;
            }

            // Some addresses are about something that isn't there, for anyone.
            if (answer!.Status is not (200 or 404)) wrong.Add($"looking only, {address}: {answer.Status}");
            foreach (var link in await page.Locator("main a[href^='/prospera/'], #over a[href^='/prospera/']").EvaluateAllAsync<string[]>("all => all.map(a => a.getAttribute('href'))"))
            {
                if (Changes(link, "GET")) wrong.Add($"looking only, {address}: a link to {link}");
            }

            foreach (var form in await page.Locator("main form[method=post][action^='/prospera/']").EvaluateAllAsync<string[]>("all => all.map(f => f.getAttribute('action'))"))
            {
                if (Changes(form, "POST")) wrong.Add($"looking only, {address}: a form to {form}");
            }

            wrong.AddRange(await page.Locator("main .pop.menu").EvaluateAllAsync<string[]>("all => all.filter(m => !m.querySelector('a, button')).map(m => m.id)").ContinueWith(t => t.Result.Select(m => $"looking only, {address}: an empty menu {m}")));
        }

        await page.Context.CloseAsync();
        return wrong;
    }
}
