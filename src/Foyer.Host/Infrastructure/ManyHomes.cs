using System.Globalization;
using Microsoft.Extensions.Configuration.Memory;

namespace Foyer.Host.Infrastructure;

/// <summary>
/// An installation with many homes, or one that's made for them: <c>Foyer:HomesUnder</c> says under which address each has its own (ADR-0028). Empty, a home runs alone, and nothing here is any different.
/// What homes that don't know each other can't share is then not there: a camera and a room's sensors, whose one address is in the server's files, and Home Assistant, which is on somebody's own network.
/// </summary>
internal static class ManyHomes
{
    public const string Key = "Foyer:HomesUnder";

    public static bool Are(IConfiguration configuration) => !string.IsNullOrWhiteSpace(configuration[Key]);

    /// <summary>What limits are where there are many, unless the server's files or Running Foyer say otherwise. Each is several times what a busy home was reckoned to need.</summary>
    private static readonly (Setting Of, int Usual)[] Usually = [(RequestLimits.Home, 9000), (RequestLimits.AtOnce, 60), (DatabaseSettings.QuestionLongest, 15), (HomeLimits.ModelsADay, 300), (HomeLimits.FetchesADay, 3000)];

    public static void SetUsual(ConfigurationManager configuration)
    {
        if (!Are(configuration)) return;
        // Before what the files say, so that they win.
        ((IConfigurationBuilder)configuration).Sources.Insert(0, new MemoryConfigurationSource { InitialData = [.. Usually.Select(u => KeyValuePair.Create(u.Of.Key!, (string?)u.Usual.ToString(CultureInfo.InvariantCulture)))] });
        // After them, so that they don't.
        configuration.AddInMemoryCollection([new("Camera:Gateway", ""), new("Camera:Source", ""), new("Camera:Control", ""), new("Ecowitt:Enabled", "false"), new("Ecowitt:BaseUrl", ""), new("Ecowitt:NurseryChannel", null)]);
    }

    /// <summary>Whether a service that whoever runs Foyer sets up can be: a camera and a station belong to one home.</summary>
    public static bool Offers(IConfiguration configuration, Services.ServiceKind kind) => !Are(configuration) || (kind != Services.ServiceKind.Camera && kind != Services.ServiceKind.Station);
}
