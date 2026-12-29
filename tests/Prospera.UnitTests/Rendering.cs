using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Prospera.UnitTests;

/// <summary>Renders one component on its own.</summary>
internal static class Rendering
{
    /// <summary>Its HTML, with entities decoded.</summary>
    public static async Task<string> RenderAsync<T>(Dictionary<string, object?> parameters, Chosen? settings = null) where T : IComponent =>
        System.Net.WebUtility.HtmlDecode(await RenderRawAsync<T>(parameters, settings));

    /// <summary>Its HTML as it is sent.</summary>
    public static async Task<string> RenderRawAsync<T>(Dictionary<string, object?> parameters, Chosen? settings = null) where T : IComponent
    {
        await using var services = new ServiceCollection().AddSingleton<Foyer.ISettings>(settings ?? new Chosen()).AddSingleton<Prospera.Server.Web.PageState>().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<T>(ParameterView.FromDictionary(parameters))).ToHtmlString());
        return html.Trim();
    }
}
