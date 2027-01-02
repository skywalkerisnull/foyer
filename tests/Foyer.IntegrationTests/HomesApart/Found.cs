using System.Reflection;
using System.Text.RegularExpressions;
using Foyer.Host;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>Everything there is that has to belong to a home or to the installation: found in Foyer itself, whole and with its real parts, in the database it has just made, and in the sources. Nothing here is written down by hand.</summary>
public sealed partial class Found(Services services) : IAsyncLifetime
{
    public const string Schemas = "('home','mise','prospera','feeding','potager','tablinum','accounts')";
    private const string Holds = "Dictionary|List|Queue|HashSet|Cache|Channel|Lazy|Semaphore|Bag|TaskCompletionSource|Timer|AsyncLocal|ConditionalWeak|KeptAnswer|Settles|PartitionedRateLimiter|Lock$";

    private IServiceCollection registered = null!;
    private NpgsqlDataSource data = null!;
    private string[] ours = [];

    public Arrangement Foyer { get; private set; } = null!;
    public Catalogue Catalogue { get; private set; } = null!;

    /// <summary>The home's rows that are there before anyone signs in, by table.</summary>
    public IReadOnlyDictionary<string, long> Filled { get; private set; } = null!;

    /// <summary>Every source in <c>src</c> but migrations and what's generated, by its path there.</summary>
    public IReadOnlyDictionary<string, string> Sources { get; private set; } = null!;

    /// <summary>Singletons and background services of ours with something in them that can change, and what.</summary>
    public IReadOnlyDictionary<string, string> Kept { get; private set; } = null!;
    public IReadOnlyDictionary<string, string> Statics { get; private set; } = null!;
    public int OnlyRead { get; private set; }
    public IReadOnlyList<string> Workers { get; private set; } = null!;
    public static string Root { get; } = Above();

    public async ValueTask InitializeAsync()
    {
        ours = [.. Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.csproj", SearchOption.AllDirectories).Select(f => Path.GetFileNameWithoutExtension(f))];
        Sources = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(Path.Combine(Root, "src"), f).Replace('\\', '/')).Where(f => !f.Split('/').Any(d => d is "obj" or "bin" or "Migrations")).Order(StringComparer.Ordinal)
            .ToDictionary(f => f, f => File.ReadAllText(Path.Combine(Root, "src", f)));
        // With a gateway named, or Lumen's services wouldn't be there to be found. Nothing answers there.
        Foyer = await Arrangement.StartAsync(services, split: false, ["mise", "prospera", "potager", "tablinum", "feeding"],
            () => [new Mise.Server.MiseModule(), new Prospera.Server.ProsperaModule(), new Feeding.Module.FeedingModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule()], s => registered = s, ["--Auth:Authority=", "--Auth:Own=true", "--Auth:PublicUrl=http://localhost:{front}", .. Arrangement.WithLumen]);
        data = NpgsqlDataSource.Create(Foyer.Database);
        Catalogue = await Catalogue.ReadAsync(data, Schemas);
        var filled = new Dictionary<string, long>();
        foreach (var table in Catalogue.Tables)
        {
            await using var count = data.CreateCommand($"SELECT count(*) FROM {string.Join('.', table.Split('.').Select(p => '"' + p + '"'))}");
            if ((long)(await count.ExecuteScalarAsync())! is > 0 and var rows) filled[table] = rows;
        }

        Filled = filled;
        Workers = [.. Foyer.Front.Services.GetServices<IHostedService>().Select(s => s.GetType()).Where(Mine).Select(t => t.FullName!).Distinct().Order(StringComparer.Ordinal)];
        Kept = FindKept();
        Statics = FindStatics();
    }

    public async ValueTask DisposeAsync()
    {
        if (data is not null) await data.DisposeAsync();
        if (Foyer is not null) await Foyer.DisposeAsync();
    }

    public Task<List<string[]>> AskAsync(string sql) => Catalogue.AskAsync(data, sql);

    /// <summary>The files something is in.</summary>
    public IEnumerable<string> In(Regex what) => Sources.Where(s => what.IsMatch(s.Value)).Select(s => s.Key);

    /// <summary>Each time it's in a file, as what's in its first group, or all of it.</summary>
    public IEnumerable<(string File, string What)> Each(Regex what) => Sources.SelectMany(s => what.Matches(s.Value).Select(m => (s.Key, m.Groups.Cast<Group>().Skip(1).FirstOrDefault(g => g.Success)?.Value ?? m.Value)));

    private bool Mine(Type type) => ours.Contains(type.Assembly.GetName().Name);

    private static string Name(Type t) => t.IsGenericType ? t.Name.Split('`')[0] + "<" + string.Join(", ", t.GetGenericArguments().Select(Name)) + ">" : t.Name;

    private SortedDictionary<string, string> FindKept()
    {
        var kept = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var all = Foyer.Front.Services;
        foreach (var one in registered.Where(d => d.Lifetime == ServiceLifetime.Singleton && !d.ServiceType.ContainsGenericParameters && d.ServiceType != typeof(IHostedService)))
        {
            var type = one.IsKeyedService ? one.KeyedImplementationType ?? all.GetKeyedService(one.ServiceType, one.ServiceKey)?.GetType() : one.ImplementationType ?? (one.ImplementationInstance ?? all.GetService(one.ServiceType))?.GetType();
            Add(type);
        }

        foreach (var worker in all.GetServices<IHostedService>()) Add(worker.GetType());
        return kept;

        void Add(Type? type)
        {
            if (type is null || !Mine(type) || type.ContainsGenericParameters) return;
            var fields = new List<string>();
            for (var t = type; t is not null && Mine(t); t = t.BaseType)
            {
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    // What's given to its constructor is another service, and is found as that.
                    if (f.Name.EndsWith(">P", StringComparison.Ordinal) || (typeof(Delegate).IsAssignableFrom(f.FieldType) && f.IsInitOnly)) continue;
                    if (!f.IsInitOnly || Regex.IsMatch(Name(f.FieldType), Holds)) fields.Add($"{(Property().Match(f.Name) is { Success: true } m ? m.Groups[1].Value : f.Name)} ({Name(f.FieldType)})");
                }
            }

            if (fields.Count > 0) kept[type.FullName!] = string.Join(", ", fields);
        }
    }

    private SortedDictionary<string, string> FindStatics()
    {
        var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var type in ours.SelectMany(a => Assembly.Load(a).GetTypes()).Where(t => !t.ContainsGenericParameters && !t.FullName!.Contains('<') && t.Namespace?.Contains(".V1", StringComparison.Ordinal) != true && t.Namespace?.Contains("Migrations", StringComparison.Ordinal) != true))
        {
            foreach (var f in type.GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly).Where(f => !f.IsLiteral && !f.Name.StartsWith("<>", StringComparison.Ordinal) && f.FieldType.Name != "FileDescriptor"))
            {
                if (f.IsInitOnly && !CouldChange().IsMatch(Name(f.FieldType))) continue;
                // A list of words in the code is only ever read. One that's written to anywhere in a file that names its class isn't.
                if (f.IsInitOnly && PlainList().IsMatch(Name(f.FieldType)))
                {
                    var written = new Regex($@"\b{Regex.Escape(f.Name)}(\[[^\]]+\]\s*=[^=]|\.(Add|TryAdd|Remove|Clear|UnionWith)\()");
                    if (!Sources.Values.Any(s => s.Contains(" " + type.Name, StringComparison.Ordinal) && written.IsMatch(s)))
                    {
                        OnlyRead++;
                        continue;
                    }
                }

                found[$"{type.FullName}.{f.Name}"] = Name(f.FieldType);
            }
        }

        return found;
    }

    private static string Above()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Foyer.slnx"))) at = at.Parent;
        return at.FullName;
    }

    [GeneratedRegex("<(.+)>")]
    private static partial Regex Property();

    [GeneratedRegex("^(Concurrent|Dictionary|List|Queue|HashSet|Channel|Lazy|Semaphore|AsyncLocal|ConditionalWeak|ThreadLocal|Lock|Object|.*Cache)")]
    private static partial Regex CouldChange();

    [GeneratedRegex("^(Dictionary|HashSet|List)")]
    private static partial Regex PlainList();
}
