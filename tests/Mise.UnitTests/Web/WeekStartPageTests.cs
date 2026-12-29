using System.Net;
using System.Text;
using AngleSharp.Dom;
using Google.Protobuf;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Mise.Contracts.Plans.V1;
using Mise.Server.Web;
using Mise.Server.Web.Components.Pages;
using Mise.UnitTests.Ui;

namespace Mise.UnitTests.Web;

/// <summary>The page the setting leads to, as WeekStartJourneyTests walks it in a browser: before, once changed, and going back.</summary>
public class WeekStartPageTests
{
    private sealed class Answers(GetWeekStartResponse now, PreviewWeekStartResponse? preview) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonFormatter.Default.Format(request.RequestUri!.AbsolutePath.EndsWith("/week-start", StringComparison.Ordinal) ? now : preview!), Encoding.UTF8, "application/json"),
        });
    }

    private sealed class At : NavigationManager
    {
        public At(string query) => Initialize("http://mise.test/", "http://mise.test/mise/week" + query);
    }

    private static Task<IElement> PageAsync(string query, string starts, PreviewWeekStartResponse? preview = null) => UiRenderer.RenderAsync<WeekStart>(configure: s =>
    {
        s.AddSingleton<NavigationManager>(new At(query));
        s.AddSupplyValueFromQueryProvider();
        s.AddSingleton(new MiseApiClient(new HttpClient(new Answers(new() { Starts = starts }, preview)) { BaseAddress = new Uri("http://mise.test/") }));
    });

    private static string[] Lines(IElement page) => [.. page.QuerySelectorAll("#week-change li").Select(li => li.TextContent)];

    [Fact]
    public async Task Opened_it_only_offers_a_day()
    {
        var page = await PageAsync("", "Saturday");
        Assert.Equal("Meal plan weeks start on", page.QuerySelector("h1")!.TextContent);
        Assert.Equal("Saturday", page.QuerySelector("#starts option[selected]")!.GetAttribute("value"));
        Assert.NotNull(page.QuerySelector("#week-choose button"));
        Assert.Empty(page.QuerySelectorAll("#week-change, #week-refused, #week-changed"));

        var same = await PageAsync("?starts=Saturday", "Saturday", new() { Starts = "Saturday", Now = "Saturday", Refused = "Your weeks already start on Saturday." });
        Assert.Contains("Your weeks already start on Saturday.", same.QuerySelector("#week-refused")!.TextContent, StringComparison.Ordinal);
        Assert.Null(same.QuerySelector("#week-change"));
    }

    /// <summary>Going back to the day before the last change says where meals go in other words, even for a meal planned since.</summary>
    [Theory]
    [InlineData(false, "1 planned meal goes to the list for the week of its date.")]
    [InlineData(true, "1 planned meal goes back to the list it was on, or to the week of its date.")]
    public async Task Before_it_changes_it_says_what_will_happen(bool putsBack, string moves)
    {
        var page = await PageAsync("?starts=Monday", "Saturday", new()
        {
            Starts = "Monday", Now = "Saturday", Number = 4, MealsMoving = 1, PutsBack = putsBack, Begun = { new BegunList { WeekStart = "2026-12-26", Becomes = "2026-12-28", Ticks = 1 } },
        });
        Assert.Equal("Monday", page.QuerySelector("#starts option[selected]")!.GetAttribute("value"));
        Assert.Equal(
        [
            "Your week will be Monday to Sunday.",
            $"The list for {PlanView.WeekRange(new(2026, 12, 26))} has been begun, so it keeps its meals, even any outside its new dates, with 1 tick. It becomes {PlanView.WeekRange(new(2026, 12, 28))}.",
            moves,
            "Past weeks change too. No meal changes its day.",
            "You can put it back.",
        ], Lines(page));
        Assert.Equal("Change to Monday", page.QuerySelector("#week-change button")!.TextContent.Trim());
        Assert.Equal(("Monday", "4", "2026-12-26"), (Sent("starts"), Sent("number"), Sent("begun")));
        string? Sent(string name) => page.QuerySelector($"#week-change input[name={name}]")!.GetAttribute("value");
    }

    [Fact]
    public async Task Changed_it_says_so_and_offers_nothing_more()
    {
        var page = await PageAsync("?done=true", "Monday");
        Assert.Contains("Your weeks start on Monday now.", page.QuerySelector("#week-changed")!.TextContent, StringComparison.Ordinal);
        Assert.Equal("Monday", page.QuerySelector("#starts option[selected]")!.GetAttribute("value"));
        Assert.Null(page.QuerySelector("#week-change"));
    }
}
