using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace Foyer.UnitTests;

/// <summary>What a part asks is narrowed to the home it's asked for (<see cref="HomesApart"/>), and nothing takes that off without a reason here.</summary>
public sealed partial class HomeFilterTests
{
    /// <summary>Files that leave the home's filter out, and why each may.</summary>
    private static readonly Dictionary<string, string> May = new()
    {
        ["Foyer.Shared/Data/HomesApart.cs"] = "says how it's done",
    };

    [Fact]
    public void Nothing_leaves_the_homes_filter_out()
    {
        var src = Path.Combine(Root(), "src");
        var does = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(src, f).Replace('\\', '/')).Where(f => !f.Split('/').Any(d => d is "obj" or "bin") && Takes(File.ReadAllText(Path.Combine(src, f)))).ToList();
        Assert.Empty(does.Except(May.Keys));
        Assert.Empty(May.Keys.Except(does));
    }

    /// <summary>One that names other filters leaves the home's on. One that names none takes them all.</summary>
    [Theory]
    [InlineData("db.Foods.IgnoreQueryFilters()", true)]
    [InlineData("db.Foods.IgnoreQueryFilters( )", true)]
    [InlineData("db.Foods.IgnoreQueryFilters([HomesApart.Filter])", true)]
    [InlineData("db.Foods.IgnoreQueryFilters([Deleted, \"home\"])", true)]
    [InlineData("db.Foods.IgnoreQueryFilters([Deleted])", false)]
    [InlineData("db.Foods.Where(f => f.Id == id)", false)]
    public void One_that_names_none_takes_them_all(string code, bool takes) => Assert.Equal(takes, Takes(code));

    private static bool Takes(string code) => Ignores().Matches(code).Any(m => m.Groups[1].Value.Trim().Length == 0 || m.Groups[1].Value.Contains("HomesApart.Filter", StringComparison.Ordinal) || m.Groups[1].Value.Contains("\"home\"", StringComparison.Ordinal)) || code.Contains("string Filter = \"home\"", StringComparison.Ordinal);

    private sealed class Thing
    {
        public Guid Id { get; set; }
    }

    private sealed class Unnamed(DbContextOptions<Unnamed> options) : PartDbContext(options)
    {
        protected override void OnPartModelCreating(ModelBuilder model) => model.Entity<Thing>().ToTable("things").HasQueryFilter(t => t.Id != Guid.Empty);
    }

    private sealed class Forgetful(DbContextOptions<Forgetful> options) : PartDbContext(options)
    {
        protected override void OnPartModelCreating(ModelBuilder model) => model.Entity<Thing>().ToTable("things");
    }

    private sealed class Dish
    {
        public Guid Id { get; set; }
        public List<Herb> Herbs { get; } = [];
        public Look Looks { get; set; } = new("green");
    }

    private sealed record Look(string Colour);

    private sealed class Seen
    {
        public string Name { get; set; } = "";
    }

    private sealed class Herb
    {
        public Guid Id { get; set; }
        public List<Dish> Dishes { get; } = [];
    }

    private sealed class Joined(DbContextOptions<Joined> options) : PartDbContext(options)
    {
        protected override void OnPartModelCreating(ModelBuilder model)
        {
            model.Entity<Dish>().HasMany(d => d.Herbs).WithMany(h => h.Dishes).UsingEntity("dish_herbs");
            model.Entity<Dish>().Ignore(d => d.Looks);
            model.Entity<Seen>().HasNoKey().ToTable("seen");
        }
    }

    /// <summary>The table between two that have many of each other, which no class stands for.</summary>
    [Fact]
    public async Task One_with_no_class_of_its_own_is_kept_apart_too()
    {
        await using var db = new Joined(Nowhere<Joined>());
        var between = db.Model.FindEntityType("dish_herbs")!;
        Assert.True(between.HasSharedClrType && between.IsKeptApart());
        var home = Guid.NewGuid();
        using (CurrentHome.Be(home))
        {
            Assert.Equal(3, db.Set<Dish>().Include(d => d.Herbs).ToQueryString().Split(".household_id = ").Length - 1);
            var dish = new Dish { Id = Guid.NewGuid() };
            dish.Herbs.Add(new Herb { Id = Guid.NewGuid() });
            db.Add(dish);
            db.ChangeTracker.DetectChanges();
            Assert.Equal(home, Assert.Single(db.ChangeTracker.Entries(), e => e.Metadata == between).Property(HomesApart.Property).CurrentValue);
        }

        using (CurrentHome.Be(Guid.NewGuid())) Assert.Contains("another home's", (await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken))).Message, StringComparison.Ordinal);
    }

    /// <summary>What a property that's ignored has is no table. One that's said to have no key is.</summary>
    [Fact]
    public void Only_tables_are_given_the_home()
    {
        using var db = new Joined(Nowhere<Joined>());
        Assert.Null(db.Model.FindEntityType(typeof(Look)));
        Assert.True(db.Model.FindEntityType(typeof(Seen))!.IsKeptApart());
    }

    private static DbContextOptions<T> Nowhere<T>() where T : DbContext => new DbContextOptionsBuilder<T>().UseNpgsql("Host=nowhere").Options;

    [Fact]
    public void A_filter_with_no_name_is_refused_rather_than_lost()
    {
        using var db = new Unnamed(Nowhere<Unnamed>());
        Assert.Contains("give it one", Assert.Throws<InvalidOperationException>(() => db.Model).Message, StringComparison.Ordinal);
    }

    /// <summary>A part that says nothing of homes: its table has the home, is asked for one, and saves only with one.</summary>
    [Fact]
    public async Task A_part_that_does_nothing_is_kept_apart()
    {
        await using var db = new Forgetful(Nowhere<Forgetful>());
        var type = db.Model.FindEntityType(typeof(Thing))!;
        Assert.True(type.IsKeptApart());
        Assert.Equal("household_id", type.FindProperty(HomesApart.Property)!.GetColumnName());
        Assert.Contains("household_id", db.Set<Thing>().ToQueryString(), StringComparison.Ordinal);
        using (CurrentHome.None()) Assert.Throws<InvalidOperationException>(() => db.Add(new Thing()));
        using (CurrentHome.Be(Guid.NewGuid())) db.Add(new Thing());
        using (CurrentHome.Be(Guid.NewGuid())) Assert.Contains("another home's", (await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken))).Message, StringComparison.Ordinal);
    }

    /// <summary>A table that's given the home in the model and not in a migration, or the other way round, or anything else that was changed without one.</summary>
    [Fact]
    public void Every_contexts_model_is_what_its_migrations_make()
    {
        foreach (var type in Ours().Where(t => t.IsSubclassOf(typeof(PartDbContext)) && t.Assembly != typeof(HomeFilterTests).Assembly))
        {
            using var db = (PartDbContext)Activator.CreateInstance(type, ((DbContextOptionsBuilder)Activator.CreateInstance(typeof(DbContextOptionsBuilder<>).MakeGenericType(type))!).UseNpgsql("Host=nowhere").Options)!;
            Assert.NotEmpty(db.Database.GetMigrations());
            Assert.False(db.Database.HasPendingModelChanges(), $"{type.Name} has changed, and no migration says so.");
        }
    }

    private static IEnumerable<Type> Ours() => Directory.GetFiles(AppContext.BaseDirectory, "*.dll").Where(f => File.Exists(Path.ChangeExtension(f, ".pdb"))).SelectMany(f => System.Reflection.Assembly.Load(Path.GetFileNameWithoutExtension(f)).GetTypes());

    /// <summary>What may be a plain context, or registered by itself, and why.</summary>
    private static readonly Dictionary<string, string> Plain = new()
    {
        ["Foyer.Host/Accounts/AccountsSetup.cs"] = "the accounts, which are no home's: on one connection of their own, apart from every home's rows",
        ["Foyer.Shared/Data/PartDbContext.cs"] = "what every other is",
        ["Foyer.Shared/ModuleDatabase.cs"] = "where each is registered, and takes no other kind",
    };

    /// <summary>A context that isn't a <see cref="PartDbContext"/>, or is registered anywhere but in <see cref="ModuleDatabase"/>, would show every home's rows to all.</summary>
    [Fact]
    public void Every_context_is_a_parts()
    {
        var src = Path.Combine(Root(), "src");
        var does = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(src, f).Replace('\\', '/')).Where(f => !f.Split('/').Any(d => d is "obj" or "bin") && PlainOnes().IsMatch(File.ReadAllText(Path.Combine(src, f)))).ToList();
        Assert.Equal(Plain.Keys.Order(StringComparer.Ordinal), does.Order(StringComparer.Ordinal));
        var found = Ours().Where(t => t.IsSubclassOf(typeof(DbContext)) && !t.IsSubclassOf(typeof(PartDbContext)));
        Assert.Equal([typeof(PartDbContext)], found);
    }

    [Theory]
    [InlineData("class Mine(DbContextOptions<Mine> o) : DbContext(o)", true)]
    [InlineData("class Mine : Microsoft.EntityFrameworkCore.DbContext", true)]
    [InlineData("class Mine<T>(int a)\n    : DbContext", true)]
    [InlineData("services.AddDbContext<Mine>(o => o.UseNpgsql(x))", true)]
    [InlineData("services.AddPooledDbContextFactory<Mine>(o => { })", true)]
    [InlineData("class Mine(DbContextOptions<Mine> o) : PartDbContext(o)", false)]
    [InlineData("Task DoAsync(DbContext db)", false)]
    public void Which_is_found(string code, bool found) => Assert.Equal(found, PlainOnes().IsMatch(code));

    private static string Root()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Foyer.slnx"))) at = at.Parent;
        return at.FullName;
    }

    [GeneratedRegex(@"\.IgnoreQueryFilters(?:<\w+>)?\(([^)]*)\)")]
    private static partial Regex Ignores();

    [GeneratedRegex(@"\bclass\s[^{;]*?[:,]\s*(\w+\.)*DbContext\b|\.Add(Pooled)?DbContext(Pool|Factory)?\b")]
    private static partial Regex PlainOnes();
}
