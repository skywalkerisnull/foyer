using Npgsql;

namespace Foyer.Host.Infrastructure;

/// <summary>
/// <c>migrate</c>: what Foyer does to its tables as it starts, and nothing else, for where whoever serves the pages may not (ADR-0028, section 3). <c>policies off</c>: the way back when a policy hides
/// something, in a second and with nothing deleted. Both as the tables' owner.
/// </summary>
internal static class DatabaseCommand
{
    private const string How = "To bring the database up to date, before a new version starts: migrate\nTo turn off what keeps homes apart in the database, where there's only one: policies off";

    public static async Task<int> RunAsync(string[] args, IReadOnlyList<IModule> catalogue, TextWriter say, CancellationToken ct = default)
    {
        if (args is not (["migrate"] or ["policies", "off"]))
        {
            await say.WriteLineAsync(How);
            return 2;
        }

        // It reads the same files and variables as the Foyer it's for.
        await using var app = FoyerApp.Create([], catalogue);
        return await RunAsync(app, args[0] == "migrate", say, ct);
    }

    internal static async Task<int> RunAsync(WebApplication app, bool migrate, TextWriter say, CancellationToken ct)
    {
        try
        {
            if (!await ModuleDatabase.IsOwnerAsync(app.Services, ct))
            {
                await say.WriteLineAsync($"This needs the user that owns the tables: give it as ConnectionStrings:{ModuleDatabase.Owner}. Nothing was changed.");
                return 1;
            }

            if (migrate)
            {
                await app.BringUpToDateAsync(ct);
                await say.WriteLineAsync("The database is up to date.");
                return 0;
            }

            await using var owner = ModuleDatabase.AsOwner(app.Services);
            await owner.OpenAsync(ct);
            var (off, why) = await HomePolicies.AllOffAsync(owner, ct);
            await say.WriteLineAsync($"Turned off on {off} tables. {why ?? $"Put {HomePolicies.Setting.Replace(":", "__", StringComparison.Ordinal)}=false in the server's files as well, or the next start turns it on again."}");
            return why is null ? 0 : 1;
        }
        catch (PostgresException e)
        {
            await say.WriteLineAsync($"The database refused: {e.MessageText}");
            return 1;
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException)
        {
            await say.WriteLineAsync(e.Message);
            return 1;
        }
    }
}
