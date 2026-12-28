using Foyer.Host.Parts;

namespace Foyer.Host.Home;

/// <summary>
/// Who runs Foyer: the adults the server's files name in <c>Foyer:RunBy</c>, and nobody when it's empty. They're asked for by <see cref="Policies.RunsFoyer"/>, which the Running Foyer page will be
/// behind (ADR-0019). Being an adult of the home isn't enough, and nobody can be let in from a page.
/// </summary>
internal static partial class RunsFoyer
{
    public const string Key = "Foyer:RunBy";

    /// <summary>Said as the front starts. How many, never who: names stay out of the logs.</summary>
    public static void SayWhoRunsFoyer(this WebApplication app)
    {
        if (app.Services.GetRequiredService<ModuleSet>().IsFront) Say(app.Logger, app.Configuration);
    }

    internal static void Say(ILogger log, IConfiguration configuration)
    {
        if (ServersOwn.Named(configuration, Key).Count is > 0 and var n) Some(log, n);
        else Nobody(log);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Foyer:RunBy names nobody, so nobody has the Running Foyer page")]
    private static partial void Nobody(ILogger log);

    [LoggerMessage(Level = LogLevel.Information, Message = "Foyer:RunBy names {Count} to run Foyer")]
    private static partial void Some(ILogger log, int count);
}
