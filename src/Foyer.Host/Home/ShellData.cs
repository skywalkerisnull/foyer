using Foyer.Host.Parts;
using Npgsql;

namespace Foyer.Host.Home;

/// <summary>An area in the switcher. Home is one, though it isn't a part.</summary>
public sealed record Area(ModuleInfo Info, bool Answering);

public sealed record Me(string Name, int Colour);

/// <summary>
/// What the frame around every page needs. It reads <c>home</c> itself rather than through the API: a part running alone draws
/// the same frame, and the API for people is in the front's container.
/// </summary>
public sealed class ShellData(PartsStore parts, ModuleSet modules, NpgsqlDataSource data, IHttpContextAccessor accessor)
{
    public static readonly ModuleInfo HomeArea = new("home", "Home", "Everything today", "home", "var(--ink)", [new("/", "Today", "home")], []);

    private Task<IReadOnlyList<Area>>? areas;

    private System.Security.Claims.ClaimsPrincipal User => accessor.HttpContext!.User;

    /// <summary>The areas this person can open, Home first.</summary>
    public Task<IReadOnlyList<Area>> AreasAsync() => areas ??= LoadAsync();

    public async Task<Me> MeAsync()
    {
        var signIn = PeopleRules.Read(User);
        if (signIn is not null)
        {
            await using var command = data.CreateCommand("SELECT name, colour FROM home.people WHERE subject = $1");
            command.Parameters.Add(new NpgsqlParameter { Value = signIn.Subject });
            await using var row = await command.ExecuteReaderAsync();
            if (await row.ReadAsync()) return new Me(row.GetString(0), row.GetInt16(1));
        }

        return new Me(signIn?.FirstName ?? "You", 1);
    }

    private async Task<IReadOnlyList<Area>> LoadAsync()
    {
        var open = new List<Area> { new(HomeArea, true) };
        foreach (var part in modules.Known)
        {
            var state = await parts.StateAsync(part.Id, User);
            if (state != PartState.Hidden) open.Add(new Area(part, state == PartState.Ready || modules.Here.Any(m => m.Info.Id == part.Id)));
        }

        return open;
    }
}
