using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Npgsql;

namespace Foyer.Host.Home;

/// <summary>An area in the switcher. Home is one, though it isn't a part.</summary>
/// <param name="Files">Changes with the part's stylesheets and scripts.</param>
public sealed record Area(ModuleInfo Info, bool Answering, string Files = "");

public sealed record Me(string Name, int Colour, string? DeviceZone = null);

/// <summary>
/// What the frame around every page needs. It reads <c>home</c> itself rather than through the API: a part running alone draws
/// the same frame, and the API for people is in the front's container.
/// </summary>
public sealed class ShellData(PartsStore parts, ModuleSet modules, ISettings settings, NpgsqlDataSource data, IHttpContextAccessor accessor)
{
    public static readonly ModuleInfo HomeArea = new("home", "Home", "Everything today", "home", "var(--ink)", [new("/", "Today", "home"), new("/calendar", "Calendar", "week")], []);

    private Task<IReadOnlyList<Area>>? areas;

    private System.Security.Claims.ClaimsPrincipal User => accessor.HttpContext!.User;

    /// <summary>The areas this person can open, Home first.</summary>
    public Task<IReadOnlyList<Area>> AreasAsync() => areas ??= LoadAsync();

    public async Task<Me> MeAsync()
    {
        var signIn = PeopleRules.Read(User);
        if (signIn is not null)
        {
            try
            {
                await using var command = data.CreateCommand("SELECT name, colour, device_zone FROM home.people WHERE subject = $1");
                command.CommandTimeout = 2;
                command.Parameters.Add(new NpgsqlParameter { Value = signIn.Subject });
                await using var row = await command.ExecuteReaderAsync();
                if (await row.ReadAsync()) return new Me(row.GetString(0), row.GetInt16(1), row.IsDBNull(2) ? "" : row.GetString(2));
            }
            catch (NpgsqlException)
            {
                // Their sign-in's own name does.
            }
        }

        return new Me(signIn?.FirstName ?? "You", 1);
    }

    private async Task<IReadOnlyList<Area>> LoadAsync()
    {
        var open = new List<Area> { new(HomeArea, true) };
        if (!User.IsMember() || accessor.HttpContext!.Items.ContainsKey(WhoGate.Asking)) return open;
        try
        {
            var all = await parts.AllAsync();
            foreach (var part in modules.InOrder(modules.Known, m => m.Id, settings, Whom.Person(User)))
            {
                var state = await parts.StateAsync(part.Id, User);
                if (state != PartState.Hidden) open.Add(new Area(part, state == PartState.Ready || modules.Here.Any(m => m.Info.Id == part.Id), all[part.Id].Files));
            }
        }
        catch (PartsUnknownException) when (accessor.HttpContext!.Items.ContainsKey(Pipeline.FailedPath))
        {
            // The page that says something's wrong mustn't need what is.
        }

        return open;
    }
}
