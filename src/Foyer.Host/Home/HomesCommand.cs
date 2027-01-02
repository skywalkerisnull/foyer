using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>
/// <c>homes</c>: the homes here, and what each may do. <c>homes may &lt;home&gt; without prospera mise</c>, <c>only-look</c> or <c>everything</c>: says it, in place of what was said before
/// (docs/design/homes-apart.md, 12a). Every container goes by it within a second or two.
/// </summary>
internal static class HomesCommand
{
    private const string How = "The homes here, and what each may do: homes\nTo say what one may do, in place of what was said before: homes may <home> everything, or only-look, or without <app> <app>, or only-look without <app>";

    public static async Task<int> RunAsync(string[] args, IEnumerable<IModule> catalogue, TextWriter say, CancellationToken ct = default)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        // Its answer is what it says.
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(_ => Pipeline.DataSource(builder.Configuration));
        builder.Services.AddModuleDatabase<HomeDbContext>(HomeDbContext.Schema);
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        return await RunAsync(args, [.. catalogue.Select(m => m.Info.Id)], scope.ServiceProvider.GetRequiredService<HomeDbContext>(), say, ct);
    }

    internal static async Task<int> RunAsync(string[] args, IReadOnlyCollection<string> parts, HomeDbContext db, TextWriter say, CancellationToken ct)
    {
        HomeMay? may = null;
        var home = Guid.Empty;
        if (args is ["may", var of, .. var words] && Guid.TryParse(of, out home)) may = Of(words);
        if (args.Length > 0 && may is null)
        {
            await say.WriteLineAsync(How);
            return 2;
        }

        // A typing mistake would leave the app there, and nobody would know.
        if (may?.Without.FirstOrDefault(p => !parts.Contains(p)) is { } wrong)
        {
            await say.WriteLineAsync($"There's no app called '{wrong}'. There are: {string.Join(", ", parts.Order(StringComparer.Ordinal))}. Nothing was changed.");
            return 2;
        }

        // For no home, as it's the installation's word.
        using var nobody = CurrentHome.None();
        try
        {
            var homes = await db.Set<HouseholdEntity>().AsNoTracking().OrderBy(h => h.CreatedAt).ThenBy(h => h.Id).Select(h => h.Id).ToListAsync(ct);
            if (may is not null)
            {
                if (!homes.Contains(home))
                {
                    await say.WriteLineAsync("There's no home with that id. Nothing was changed.");
                    return 2;
                }

                var (mark, kept) = (HomeMay.MarkOf(home), may.Kept);
                if (kept is null) await db.Set<ServerMarkEntity>().Where(m => m.Id == mark).ExecuteDeleteAsync(ct);
                else if (await db.InsertMissingAsync(new ServerMarkEntity { Id = mark, Value = kept }, ct) == 0) await db.Set<ServerMarkEntity>().Where(m => m.Id == mark).ExecuteUpdateAsync(m => m.SetProperty(x => x.Value, kept), ct);
            }

            var said = await db.Set<ServerMarkEntity>().AsNoTracking().Where(m => m.Id.StartsWith("may:")).ToDictionaryAsync(m => m.Id, m => m.Value, ct);
            foreach (var id in may is null ? homes : [home]) await say.WriteLineAsync($"{id:D}  {Says(HomeMay.Read(said.GetValueOrDefault(HomeMay.MarkOf(id))))}");
            return 0;
        }
        catch (Exception e) when (e is System.Data.Common.DbException or InvalidOperationException { InnerException: System.Data.Common.DbException } or TimeoutException)
        {
            await say.WriteLineAsync("The database didn't answer, or this version of Foyer hasn't been started on it yet. Nothing was changed.");
            return 1;
        }
    }

    /// <summary>Null when it isn't said right.</summary>
    private static HomeMay? Of(string[] words) => words switch
    {
        ["everything"] => HomeMay.Everything,
        ["only-look"] => new([], true),
        ["without", _, ..] => new([.. words[1..]], false),
        ["only-look", "without", _, ..] => new([.. words[2..]], true),
        _ => null,
    };

    private static string Says(HomeMay may) => may.Kept is null ? "may do everything"
        : string.Join(", ", new[] { may.OnlyLook ? "may only look" : null, may.Without.Count > 0 ? "may not have " + string.Join(" or ", may.Without.Order(StringComparer.Ordinal)) : null }.OfType<string>());
}
