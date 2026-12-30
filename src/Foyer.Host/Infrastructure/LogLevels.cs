using Foyer.Host.Home;
using Microsoft.Extensions.Options;

namespace Foyer.Host.Infrastructure;

/// <summary>
/// How much is written in the log, as whoever runs Foyer has chosen on its page (<see cref="ServerSettings.LogLevel"/>). Asked at each line, so it's live. It only ever leaves more out than the server's
/// files do: what's finer than usual may quote what people wrote, so that's asked for on the server alone. What the files say of one library stays, as that's said by its name; one they don't name goes by this as Foyer's own does. Neither they nor this get more than errors out of the library that answers assistants (<see cref="QuietFailures.LeastOf"/>).
/// </summary>
internal sealed class LogLevels(ISettings settings, IConfiguration configuration) : IConfigureOptions<LoggerFilterOptions>
{
    public const string InFiles = "Logging:LogLevel:Default";

    public static void Use(IServiceCollection services) => services.AddSingleton<IConfigureOptions<LoggerFilterOptions>, LogLevels>();

    /// <summary>After the files' own rules, so that among those for everything it's the one that counts.</summary>
    public void Configure(LoggerFilterOptions options)
    {
        var files = configuration.GetValue(InFiles, LogLevel.Information);
        options.Rules.Add(new(null, null, null, (_, _, level) => level >= files && level >= Enum.Parse<LogLevel>(settings.Get(ServerSettings.LogLevel))));
    }
}
