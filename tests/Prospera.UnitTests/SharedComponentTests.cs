using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Prospera.Server.Web.Components.Shared;

namespace Prospera.UnitTests;

/// <summary>The markup of the small shared components is that of docs/design/reference.html.</summary>
public class SharedComponentTests
{
    [Fact]
    public async Task Money_says_which_way_it_went()
    {
        Assert.Equal("<span class=\"money money--in\">+$120.00</span>", await RenderAsync<Money>(new() { ["Cents"] = 12000L, ["Flow"] = true }));
        Assert.Equal("<span class=\"money\">\u2212$45.00</span>", await RenderAsync<Money>(new() { ["Cents"] = -4500L, ["Flow"] = true }));
        Assert.Equal("<span class=\"money money--debt\">\u2212$45.00</span>", await RenderAsync<Money>(new() { ["Cents"] = -4500L, ["Debt"] = true }));
    }

    [Theory]
    [InlineData(2, false, "owner owner--p2")]
    [InlineData(4, false, "owner")]
    [InlineData(1, true, "owner owner--joint")]
    public async Task An_owner_has_their_mark(int order, bool joint, string css) =>
        Assert.Equal($"<span class=\"{css}\">Sam</span>", await RenderAsync<OwnerLabel>(new() { ["Name"] = "Sam", ["Order"] = order, ["Joint"] = joint }));

    [Fact]
    public async Task A_pager_has_no_link_where_there_is_no_page()
    {
        var html = await RenderAsync<Pager>(new() { ["From"] = 1, ["To"] = 50, ["Total"] = 1234, ["OlderHref"] = "/transactions?page=2" });

        Assert.Contains("1 to 50 of 1,234", html);
        Assert.Contains("<a class=\"btn\" aria-disabled=\"true\">Newer</a>", html);
        Assert.Contains("<a class=\"btn\" href=\"/transactions?page=2\">Older</a>", html);
    }

    [Fact]
    public async Task A_charts_table_labels_each_cell_for_phones()
    {
        RenderFragment row = builder =>
        {
            builder.OpenElement(0, "tr");
            builder.OpenComponent<Cell>(1);
            builder.AddComponentParameter(2, "Label", "Balance");
            builder.AddComponentParameter(3, "Right", true);
            builder.AddComponentParameter(4, "ChildContent", (RenderFragment)((RenderTreeBuilder b) => b.AddContent(0, "x")));
            builder.CloseComponent();
            builder.CloseElement();
        };

        var html = await RenderAsync<DataTable>(new() { ["Columns"] = new StackedTable.Column[] { new("Date"), new("Balance", Right: true) }, ["ChildContent"] = row });

        Assert.StartsWith("<details class=\"data-table\">", html);
        Assert.Contains("<table class=\"table table--stack\">", html);
        Assert.Contains("<th scope=\"col\">Date</th><th scope=\"col\" class=\"r\">Balance</th>", html);
        Assert.Contains("<td class=\"r\" data-label=\"Balance\"><div>x</div></td>", html);
    }

    private static async Task<string> RenderAsync<T>(Dictionary<string, object?> parameters) where T : IComponent
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<T>(ParameterView.FromDictionary(parameters))).ToHtmlString());
        return System.Net.WebUtility.HtmlDecode(html).Trim();
    }
}
