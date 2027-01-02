using Foyer.Host.Auth;
using Foyer.Host.Data;
using Foyer.Host.Files;
using Foyer.Host.Infrastructure;
using Microsoft.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore.Models;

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
        foyer runners        who runs Foyer, besides those Foyer:RunBy names
        foyer runners add <username>
        foyer runners remove <username>
        foyer new-keys       if a key that signs Foyer's tokens may have got out: a new one at once, and everyone signs in again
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
            case ["runners"]:
                return await WithAccountsAsync(RunnersAsync, say, ct);
            case ["runners", "add", var username]:
                return await WithAccountsAsync((services, to, stop) => RunsAsync(services, username, true, to, stop), say, ct);
            case ["runners", "remove", var username]:
                return await WithAccountsAsync((services, to, stop) => RunsAsync(services, username, false, to, stop), say, ct);
            case ["new-keys"]:
                return await WithAccountsAsync(NewKeysAsync, say, ct);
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
        builder.Services.AddSessionKeys(builder.Configuration);
        builder.Services.AddSingleton<SigningKeys>();
        builder.Services.AddSingleton(_ => Pipeline.DataSource(builder.Configuration));
        builder.Services.AddModuleDatabase<HomeDbContext>(HomeDbContext.Schema);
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
        catch (Exception e) when (Unanswered(e))
        {
            await say.WriteLineAsync(NoDatabase);
            return 1;
        }
    }

    internal static async Task<int> RunnersAsync(IServiceProvider services, TextWriter say, CancellationToken ct)
    {
        if (!FoyerAuthOptions.IsOwnProvider(services.GetRequiredService<IConfiguration>()))
        {
            await say.WriteLineAsync("People sign in to this Foyer with another provider (Auth:Authority), so only Foyer:RunBy says who runs it. Nothing was done.");
            return 2;
        }

        try
        {
            var all = await services.GetRequiredService<AccountsDbContext>().Accounts.Where(a => a.RunsFoyer).OrderBy(a => a.Username).Select(a => new { a.Username, a.Name }).ToListAsync(ct);
            foreach (var one in all) await say.WriteLineAsync($"{one.Username}  {one.Name}");
            if (all.Count == 0) await say.WriteLineAsync("Nobody is marked as running Foyer.");
            return 0;
        }
        catch (Exception e) when (Unanswered(e))
        {
            await say.WriteLineAsync(NoDatabase);
            return 1;
        }
    }

    /// <summary>Gives the mark, or takes it. The last one stays, as otherwise nobody would have the Running Foyer page.</summary>
    internal static async Task<int> RunsAsync(IServiceProvider services, string username, bool runs, TextWriter say, CancellationToken ct)
    {
        if (!FoyerAuthOptions.IsOwnProvider(services.GetRequiredService<IConfiguration>()))
        {
            await say.WriteLineAsync("People sign in to this Foyer with another provider (Auth:Authority), so only Foyer:RunBy says who runs it. Nothing was done.");
            return 2;
        }

        try
        {
            var (db, key) = (services.GetRequiredService<AccountsDbContext>(), username.Trim().ToUpperInvariant());
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // So that the last two can't each be taken at once.
            await db.TakeTurnAsync("accounts.runners", ct);
            var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.UsernameKey == key, ct);
            var (done, says) = account is null ? (false, "Nobody has that username. Nothing was done.")
                : account.RunsFoyer == runs ? (false, runs ? $"{account.Name} runs Foyer already. Nothing was done." : $"{account.Name} isn't marked as running Foyer. Nothing was done.")
                : !runs && !await db.Accounts.AnyAsync(a => a.RunsFoyer && a.Id != account.Id, ct) ? (false, $"{account.Name} is the last one marked. Add another first. Nothing was done.")
                : (true, runs ? $"{account.Name} runs Foyer now, in a few seconds, wherever they're an adult." : $"{account.Name} doesn't run Foyer any more, in a few seconds, unless Foyer:RunBy names them.");
            if (done)
            {
                await db.Accounts.Where(a => a.Id == account!.Id).ExecuteUpdateAsync(a => a.SetProperty(x => x.RunsFoyer, runs).SetProperty(x => x.Version, x => x.Version + 1), ct);
                await transaction.CommitAsync(ct);
            }

            await say.WriteLineAsync(says);
            return done ? 0 : 1;
        }
        catch (Exception e) when (Unanswered(e))
        {
            await say.WriteLineAsync(NoDatabase);
            return 1;
        }
    }

    internal static async Task<int> NewKeysAsync(IServiceProvider services, TextWriter say, CancellationToken ct)
    {
        if (!FoyerAuthOptions.IsOwnProvider(services.GetRequiredService<IConfiguration>()))
        {
            await say.WriteLineAsync("People sign in to this Foyer with another provider (Auth:Authority), whose keys these aren't. Nothing was done.");
            return 2;
        }

        try
        {
            var db = services.GetRequiredService<AccountsDbContext>();
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                await services.GetRequiredService<SigningKeys>().AllNewAsync(db, ct);
                var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
                await db.Sessions.Where(s => s.EndedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedAt, now), ct);
                await db.Set<OpenIddictEntityFrameworkCoreToken<Guid>>().ExecuteDeleteAsync(ct);
                await db.Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>().ExecuteDeleteAsync(ct);
                await transaction.CommitAsync(ct);
            }

            // After the other, as what's here could only be renewed by it.
            await services.GetRequiredService<HomeDbContext>().KeptSignIns.ExecuteDeleteAsync(ct);
            await say.WriteLineAsync("There's a new key, and the old ones are forgotten. Within a minute nothing signed with them is taken any more, and everyone signs in again.");
            return 0;
        }
        catch (Exception e) when (Unanswered(e))
        {
            await say.WriteLineAsync(NoDatabase + " Doing it again is safe.");
            return 1;
        }
    }

    private const string NoDatabase = "The database didn't answer, or this version of Foyer hasn't been started on it yet, so nothing was done.";

    private static bool Unanswered(Exception e) => e is System.Data.Common.DbException or TimeoutException or InvalidOperationException { InnerException: System.Data.Common.DbException };
}
