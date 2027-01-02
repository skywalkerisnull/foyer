using Foyer.Host.Files;
using Foyer.Host.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>
/// What whoever runs the server types there: <c>docker compose exec foyer foyer first-code</c>. It has the container's own settings, and asks nobody who they are: whoever can run it can read the database already.
/// It's the same program as Foyer, told apart by its first word, so that one that's misspelt never starts a second Foyer.
/// </summary>
internal static class FoyerCommand
{
    /// <summary>What the image's <c>foyer</c> puts before what was typed (Dockerfile).</summary>
    public const string Word = "command";

    private const string How = """
        foyer first-code     a code for the first person, when nobody has an account yet
        foyer files copy --from <store> --to <store>
        foyer files claim    the files in the store in use are this Foyer's own
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter say, CancellationToken ct = default)
    {
        switch (args)
        {
            case ["files", ..]:
                return await FilesCommand.RunAsync(args[1..], say, ct);
            case ["first-code"]:
                return await WithAccountsAsync(FirstCodeAsync, say, ct);
            default:
                await say.WriteLineAsync(How);
                return args is [] or ["help" or "--help" or "-h"] ? 0 : 2;
        }
    }

    private static async Task<int> WithAccountsAsync(Func<IServiceProvider, TextWriter, CancellationToken, Task<int>> work, TextWriter say, CancellationToken ct)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        // Its answer is what it says. A library's own log might repeat an address.
        builder.Logging.ClearProviders();
        if (!AccountsSetup.AreHere(builder.Configuration, true))
        {
            await say.WriteLineAsync($"Foyer's own accounts aren't turned on here ({AccountsSetup.OwnKey}). Nothing was done.");
            return 2;
        }

        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddAccountsDatabase(builder.Configuration);
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider, say, ct);
    }

    internal static async Task<int> FirstCodeAsync(IServiceProvider services, TextWriter say, CancellationToken ct)
    {
        try
        {
            if (await services.GetRequiredService<AccountsDbContext>().Accounts.AnyAsync(ct))
            {
                await say.WriteLineAsync("Somebody has an account already, so there's no first person any more. An adult of the home can invite others. Nothing was done.");
                return 1;
            }

            var code = await services.GetRequiredService<OneTimeCodes>().MakeAsync(OneTimeCodes.First, OneTimeCodes.FirstLasts, ct);
            await say.WriteLineAsync($"{code}\n\nType it on Foyer's first page. It's good once, for {OneTimeCodes.FirstLasts.TotalMinutes:0} minutes. One made before it isn't good any more.");
            return 0;
        }
        catch (Exception e) when (e is System.Data.Common.DbException or TimeoutException or InvalidOperationException { InnerException: System.Data.Common.DbException })
        {
            await say.WriteLineAsync("The database didn't answer, or this version of Foyer hasn't been started on it yet. Nothing was done.");
            return 1;
        }
    }
}
