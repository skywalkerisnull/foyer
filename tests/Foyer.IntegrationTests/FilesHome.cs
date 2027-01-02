using Foyer.Host.Data;
using Foyer.Host.Files;
using Foyer.Host.Home;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.Tests;

/// <summary>A home on a database of its own, with one part that keeps photos, and a clock that can be moved on: as much of Foyer as looks after files.</summary>
internal sealed class FilesHome : IAsyncDisposable
{
    private const string Part = "alpha";
    private readonly ServiceProvider services;
    private readonly Later clock = new();

    private readonly string database;
    private readonly Guid one;

    private FilesHome(string database, FileStore store, Guid one, Guid first)
    {
        (this.database, this.one) = (database, one);
        var homes = new Homes();
        homes.Is(one);
        services = new ServiceCollection().AddLogging().AddSingleton(NpgsqlDataSource.Create(database)).AddSingleton<TimeProvider>(clock).AddSingleton<ISettings>(new Chosen())
            .AddModuleDatabase<HomeDbContext>(HomeDbContext.Schema).AddModuleDatabase<PhotosDbContext>(Part).AddScoped<IFilesInUse, Photos>()
            .AddSingleton(new ChosenStore(store)).AddSingleton(homes).AddSingleton(new FirstHome(first)).AddSingleton<StoreMark>().AddSingleton<Foyer.Host.Parts.Presence>().AddSingleton<FilesWatch>()
            .AddKeyedSingleton<IFiles>(Part, (sp, _) => new PartFiles(Part, sp.GetRequiredService<ChosenStore>(), sp.GetRequiredService<ISettings>(), sp.GetRequiredService<StoreMark>().IsOursAsync, sp.GetRequiredService<FirstHome>())).BuildServiceProvider();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<FilesHome> NewAsync(Services containers, FileStore store)
    {
        var one = Guid.NewGuid();
        var home = new FilesHome(await containers.NewDatabaseAsync(), store, one, one);
        await ModuleDatabase.MigrateAsync<HomeDbContext>(home.services, Ct);
        await home.InAsync(async (PhotosDbContext db) => { await db.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(Ct); return 0; });
        return home;
    }

    /// <summary>Another home in the same database and store, which has no files from before.</summary>
    public FilesHome Another() => new(database, services.GetRequiredService<ChosenStore>().Store!, Guid.NewGuid(), one);

    public Guid Id => one;

    public IFiles Files => services.GetRequiredKeyedService<IFiles>(Part);

    public Task<Whose> WhoseAsync() => services.GetRequiredService<StoreMark>().LookAsync(Ct);

    public Task<string> MarkAsync() => InAsync((HomeDbContext db) => StoreMark.OfHomeAsync(db, Ct));

    /// <summary>A file and its row, or the row alone.</summary>
    public async Task KeepAsync(string name, bool file = true)
    {
        using var _ = CurrentHome.Be(one);
        if (file) await Files.PutAsync(name, new MemoryStream([1]), "image/jpeg", Ct);
        await InAsync(async (PhotosDbContext db) => { db.Add(new PhotoEntity { Name = name }); return await db.SaveChangesAsync(Ct); });
    }

    public Task LetGoAsync(string name) => InAsync(async (PhotosDbContext db) =>
    {
        await db.LetFilesGoAsync([name], clock.GetUtcNow(), Ct);
        return await db.Set<PhotoEntity>().Where(p => p.Name == name).ExecuteDeleteAsync(Ct);
    });

    public Task<int> ToGoAsync() => InAsync((PhotosDbContext db) => db.Set<FileToRemoveEntity>().CountAsync(Ct));

    /// <summary>The background work, once now and once when that many days have gone by.</summary>
    public async Task<FilesLookedAtEntity> TidyAsync(int days = 0)
    {
        var watch = services.GetRequiredService<FilesWatch>();
        await watch.TidyAsync(Ct);
        clock.On += TimeSpan.FromDays(days);
        await watch.TidyAsync(Ct);
        await watch.LookAsync(Ct);
        return await InAsync((HomeDbContext db) => db.FilesLookedAt.AsNoTracking().SingleAsync(Ct));
    }

    private async Task<T> InAsync<TContext, T>(Func<TContext, Task<T>> what) where TContext : DbContext
    {
        using var here = CurrentHome.Be(one);
        await using var scope = services.CreateAsyncScope();
        return await what(scope.ServiceProvider.GetRequiredService<TContext>());
    }

    public ValueTask DisposeAsync() => services.DisposeAsync();

    private sealed class Later : TimeProvider
    {
        public TimeSpan On { get; set; }
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + On;
    }

    private sealed class PhotoEntity
    {
        public required string Name { get; set; }
    }

    private sealed class PhotosDbContext(DbContextOptions<PhotosDbContext> options) : PartDbContext(options)
    {
        protected override void OnPartModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasDefaultSchema(Part);
            modelBuilder.Entity<PhotoEntity>().ToTable("photos").HasKey(p => p.Name);
            modelBuilder.HasFiles();
        }
    }

    private sealed class Photos(PhotosDbContext db) : IFilesInUse
    {
        string IFilesInUse.Part => Part;
        public DbContext Db => db;
        public async Task<IReadOnlySet<string>> NamesAsync(CancellationToken ct) => (await db.Set<PhotoEntity>().Select(p => p.Name).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
    }
}
