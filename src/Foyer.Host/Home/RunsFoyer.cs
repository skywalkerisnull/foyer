using Foyer.Host.Parts;

namespace Foyer.Host.Home;

/// <summary>
/// Who runs Foyer: the adults the server's files name in <c>Foyer:RunBy</c>, with Foyer's own accounts also those marked by the server's own command, and nobody otherwise. They're asked for by <see cref="Policies.RunsFoyer"/>, which the Running Foyer page is
/// behind (ADR-0019). Being an adult of the home isn't enough, and nobody can be let in from a page.
/// </summary>
internal static partial class RunsFoyer
{
    public const string Key = "Foyer:RunBy";

    /// <summary>On an adult of this home whose own account of Foyer's is marked (<see cref="Accounts.Runners"/>). Put there for each request, and never believed from outside.</summary>
    internal const string ClaimType = "foyer_runs";

    /// <summary>Said as the front starts. How many, never who: names stay out of the logs.</summary>
    public static void SayWhoRunsFoyer(this WebApplication app)
    {
        if (app.Services.GetRequiredService<ModuleSet>().IsFront) Say(app.Logger, app.Configuration);
    }

    internal static void Say(ILogger log, IConfiguration configuration)
    {
        if (ServersOwn.Named(configuration, Key).Count is > 0 and var n) Some(log, n);
        else if (Auth.FoyerAuthOptions.IsOwnProvider(configuration)) Marked(log);
        else Nobody(log);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Foyer:RunBy names nobody, so nobody has the Running Foyer page")]
    private static partial void Nobody(ILogger log);

    [LoggerMessage(Level = LogLevel.Information, Message = "Foyer:RunBy names nobody, so only those the server's 'foyer runners' lists have the Running Foyer page")]
    private static partial void Marked(ILogger log);

    [LoggerMessage(Level = LogLevel.Information, Message = "Foyer:RunBy names {Count} to run Foyer")]
    private static partial void Some(ILogger log, int count);
}
