using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Web;

/// <summary>Walks every address there is, so a new one is held to the same.</summary>
public partial class EveryAddressTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex(@"\{[^{}]*(?:\{[^{}]*\}[^{}]*)*\}")]
    private static partial Regex Place();

    /// <summary>The camera, Lumen's model and the room's sensors each need a setting. None is given here, as when Foyer is started without feeding.env.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task With_nothing_set_up_every_page_is_whole(bool split)
    {
        await using var app = await FeedingApp.StartAsync(containers, null, split);
        using var api = await app.ApiAsync();
        var egg = await api.FoodAsync("Egg");
        var meal = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = egg.Id } } });
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 });
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true });
        var eaten = (await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "UTC", FoodIds = { egg.Id } })).Servings[0].Id;
        var gone = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Notes = "Not one after all" });
        using (await api.DeleteAsync($"/feeding/v1/feeds/{gone.Id}", Ct)) { }
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        string[] forms = ["feed", "nappy", "sleep", "dose", "measurement", "event", "solids", "reaction"];
        var pages = typeof(FeedingModule).Assembly.GetTypes().SelectMany(t => t.GetCustomAttributes(typeof(RouteAttribute), false).Cast<RouteAttribute>()).Select(r => r.Template).ToList();
        Assert.NotEmpty(pages);
        var adult = await app.SignInAsync("sam");
        await app.GiveAsync("feeding.clear", "sam"); // Nobody has it until it's given.
        foreach (var page in pages)
        {
            IEnumerable<string> addresses = page switch
            {
                "/feeding/foods/{Id:int}" => [$"/feeding/foods/{egg.Id}"],
                "/feeding/meals/{Id:int}" => [$"/feeding/meals/{meal.Id}"],
                "/feeding/medicines/{Id:int}" => [$"/feeding/medicines/{medicine.Id}"],
                "/feeding/timeline/{Kind}/{Id:int}" => [$"/feeding/timeline/feed/{feed.Id}"],
                "/feeding/timeline/{Kind}/{Id:int}/deleted" => [$"/feeding/timeline/feed/{gone.Id}/deleted"],
                "/feeding/solids/sitting/{Id}" => [$"/feeding/solids/sitting/{eaten}", $"/feeding/timeline/solids/{eaten[5..]}"],
                "/feeding/solids/plan/{Date}/{Meal}" => [$"/feeding/solids/plan/{today}/lunch"],
                "/feeding/log/{Kind}" => forms.Select(f => "/feeding/log/" + f),
                "/feeding/charts/{Name}" => Regex.Matches(await adult.PageAsync("/feeding/charts"), "href=\"(/feeding/charts/[a-z-]+)").Select(m => m.Groups[1].Value).Distinct(),
                // There's no conversation until there's a model to have one with.
                "/feeding/lumen/{Id:int}" => [],
                _ => [page],
            };
            foreach (var address in addresses)
            {
                Assert.False(address.Contains('{'), $"Say here what {page} opens with.");
                using var answer = await adult.GetAsync(address, Ct);
                var html = await answer.Content.ReadAsStringAsync(Ct);
                Assert.True(answer.StatusCode == HttpStatusCode.OK, $"{address}: {(int)answer.StatusCode}");
                Assert.Contains("id=\"main\"", html);
                Assert.Contains("</html>", html);
            }
        }

        Assert.Contains("This is what was asked before.", WebUtility.HtmlDecode(await adult.PageAsync("/feeding/lumen")));
        Assert.DoesNotContain("<video", await adult.PageAsync("/feeding/camera"));
    }

    [Fact]
    public async Task A_child_and_a_stranger_are_refused_at_every_address()
    {
        await using var whole = await FeedingApp.StartAsync(containers);
        await using var split = await FeedingApp.StartAsync(containers, null, true);
        var addresses = whole.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("feeding", StringComparison.OrdinalIgnoreCase) && !e.RoutePattern.RawText.Contains("_assets", StringComparison.Ordinal))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET", "POST"]).Select(m => (Method: m, Path: "/" + Place().Replace(e.RoutePattern.RawText!.TrimStart('/'), "1"))))
            .Where(a => a.Method is "GET" or "POST" or "PATCH" or "DELETE" or "PUT").Distinct().ToList();
        Assert.True(addresses.Count > 100, $"Only {addresses.Count} found.");
        List<string> let = [];
        foreach (var app in (FeedingApp[])[whole, split])
        {
            using var adult = await app.ApiAsync();
            await adult.PostAsync<Medicine>("medicines", new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 });
            // Followed, a way to the sign-in page would look like an answer.
            using var signed = await app.ApiAsync("child");
            using var child = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = app.Address, DefaultRequestHeaders = { Authorization = signed.DefaultRequestHeaders.Authorization } };
            using var nobody = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = app.Address };
            var browser = await app.SignInAsync("child-robin");
            foreach (var (method, path) in addresses)
            {
                foreach (var (who, client) in (ValueTuple<string, HttpClient>[])[("child", child), ("child's browser", browser), ("nobody", nobody)])
                {
                    using var ask = new HttpRequestMessage(new HttpMethod(method), path);
                    var grpc = path.Contains("/feeding.v1.", StringComparison.Ordinal);
                    if (grpc)
                    {
                        // An empty message, as a gRPC client sends it.
                        ask.Content = new ByteArrayContent(new byte[5]) { Headers = { ContentType = new("application/grpc") } };
                    }
                    else if (method is not "GET") ask.Content = path.Contains("/v1/", StringComparison.Ordinal) ? new StringContent("{}", Encoding.UTF8, "application/json") : new FormUrlEncodedContent([]);
                    using var answer = await client.SendAsync(ask, Ct);
                    // Pages don't take a token, so whoever comes with only that is sent to sign in, as a stranger is.
                    var toSignIn = answer.StatusCode == HttpStatusCode.Redirect && answer.Headers.Location!.ToString().StartsWith(containers.Issuer, StringComparison.Ordinal);
                    var refused = answer.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound || (who != "child's browser" && toSignIn)
                        // Foyer's page for "nothing is there" takes only GET and POST.
                        || (method is "PATCH" or "DELETE" && path.StartsWith("/feeding/camera/", StringComparison.Ordinal) && answer.StatusCode == HttpStatusCode.MethodNotAllowed);
                    if (!refused) let.Add($"{(app == whole ? "whole" : "split")}, {who}: {method} {path} {(int)answer.StatusCode}");
                }
            }

            Assert.Single((await adult.GetAsync<ListMedicinesResponse>("medicines")).Medicines);
        }

        Assert.True(let.Count == 0, string.Join('\n', let));
    }
}
