using System.ComponentModel;
using Foyer.Host.Assistants;
using Foyer.Host.Home;
using ModelContextProtocol.Server;

namespace Foyer.Host.Weather;

/// <summary>The weather for assistants: to read. Where home is, is said by an adult in Foyer (ADR-0008).</summary>
[McpServerToolType]
internal sealed class WeatherTools(HomeClient api)
{
    [Rpc("GetWeather")]
    [McpServerTool(Name = "weather", Title = "The weather at home", ReadOnly = true, OpenWorld = false)]
    [Description("The forecast by hour and day, the last days as they were modelled, and the usual climate and frosts. Say how old it is when stale is true, never give weather over a day old (ageMinutes over 1440) as now, and give the credit.")]
    public async Task<string> Weather([Description("YYYY-MM-DD. Leave out for yesterday.")] string? from = null, [Description("YYYY-MM-DD. Leave out for six days from now.")] string? to = null, CancellationToken ct = default) =>
        Json.Of(await api.WeatherAsync(from ?? "", to ?? "", ct));
}
