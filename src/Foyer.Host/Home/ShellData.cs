using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;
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
internal sealed class ShellData(PartsStore parts, Homes homes, AccountHomes accounts, ModuleSet modules, ISettings settings, IServiceScopeFactory scopes, IHttpContextAccessor accessor)
{
    public static readonly ModuleInfo HomeArea = new("home", "Home", "Everything today", "home", "var(--ink)", [new("/", "Today", "home"), new("/calendar", "Calendar", "week")], []);

    private Task<IReadOnlyList<Area>>? areas;
    private Task<IReadOnlyList<HomeOf>?>? theirs;

    private System.Security.Claims.ClaimsPrincipal User => accessor.HttpContext!.User;

    /// <summary>The areas this person can open, Home first.</summary>
    public Task<IReadOnlyList<Area>> AreasAsync() => areas ??= LoadAsync();

    /// <summary>The homes they're in. Null while Foyer has only one, as nothing is to be said of it, and where it couldn't be asked.</summary>
    internal Task<IReadOnlyList<HomeOf>?> HomesAsync() => theirs ??= TheirsAsync();

    private async Task<IReadOnlyList<HomeOf>?> TheirsAsync()
    {
        if (homes.OnlyOne || User.Identity?.IsAuthenticated != true) return null;
        try
        {
            return await accounts.OfAsync(User, accessor.HttpContext!.RequestAborted);
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException { InnerException: NpgsqlException })
        {
            return null;
        }
    }

    public async Task<Me> MeAsync()
    {
        var signIn = PeopleRules.Read(User);
        if (signIn is not null)
        {
            try
            {
                // On a connection of its own: a page's pieces may each ask something at once.
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
                db.Database.SetCommandTimeout(2);
                if (await db.People.Where(p => p.Subject == signIn.Subject).Select(p => new { p.Name, p.Colour, p.DeviceZone }).FirstOrDefaultAsync() is { } me) return new Me(me.Name, me.Colour, me.DeviceZone ?? "");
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
