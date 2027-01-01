using Prospera.DemoData;

namespace Foyer.MadeUp;

internal static class MadeUpProgram
{
    private const string Usage = """
        Fills an empty Foyer on this machine with an invented household, through its API. It needs the mock sign-in, as deploy/try has.

          --server URL     Foyer; http://localhost:5620 when left out
          --authority URL  its mock sign-in; http://localhost:5621/foyer when left out
        """;

    private static async Task<int> Main(string[] args)
    {
        try
        {
            var (server, authority) = (new Uri("http://localhost:5620/"), new Uri("http://localhost:5621/foyer"));
            for (var i = 0; i < args.Length; i += 2)
            {
                var address = i + 1 < args.Length && Uri.TryCreate(args[i + 1].TrimEnd('/'), UriKind.Absolute, out var said) ? said : throw new RefusedException(Usage);
                if (args[i] == "--server") server = new(address.AbsoluteUri.TrimEnd('/') + "/");
                else if (args[i] == "--authority") authority = address;
                else throw new RefusedException(Usage);
            }

            var home = new Household(server, authority);
            await home.CheckAsync();
            await FillAsync(home, new When(TimeProvider.System), Console.Out);
            Console.WriteLine($"Done. Open {server.AbsoluteUri.TrimEnd('/')} and sign in as Alex.");
            return 0;
        }
        catch (RefusedException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }

    public static async Task FillAsync(Household home, When when, TextWriter output)
    {
        // Money first: it's the one that checks the most before it adds anything.
        foreach (var (what, fill) in new (string, Func<Task>)[]
        {
            ("the people", () => People.FillAsync(home)), ("the money", () => Money.FillAsync(home, when)), ("the kitchen", () => Kitchen.FillAsync(home, when)),
            ("the baby", () => Baby.FillAsync(home, when)), ("the garden", () => Garden.FillAsync(home, when)), ("things and papers", () => Things.FillAsync(home, when)),
        })
        {
            output.WriteLine($"Adding {what}.");
            await fill();
        }
    }
}

/// <summary>Two adults and three children, one of them a baby. They're nobody.</summary>
internal static class People
{
    public static async Task FillAsync(Household home)
    {
        var year = DateTime.UtcNow.Year;
        foreach (var name in (string[])["Alex", "Sam", "Ella", "Robin"]) await home.SignInAsync(name);
        await home.PostAsync("Alex", "v1/people", new { name = "Pip", role = "HOUSEHOLD_ROLE_CHILD", birthYear = year, neverSignsIn = true });

        // A home that's been going a while has answered these.
        foreach (var step in new[] { "home.apps", "home.people", "home.place" }) await home.PutAsync("Alex", "v1/setup/steps/" + step, new { state = "SETUP_STATE_DONE" });
        await home.PutAsync("Alex", "v1/setup/steps/home.phone", new { state = "SETUP_STATE_NOT_FOR_US" });
        // The kitchen has people of its own, with what each eats.
        foreach (var (name, portion, age, allergies, dislikes) in new (string, double, int, string[], string[])[]
        {
            ("Alex", 1, 38, [], []), ("Sam", 1.5, 40, [], ["coriander"]), ("Ella", 0.75, 9, ["cashew"], ["mushroom"]), ("Robin", 0.5, 6, [], ["zucchini"]),
        })
        {
            var me = (await home.PostAsync(name, "mise/v1/people:claim"));
            var id = me["id"]!.GetValue<string>();
            await home.PutAsync("Alex", $"mise/v1/people/{id}", new { id, name, role = age > 17 ? "HOUSEHOLD_ROLE_PARENT" : "HOUSEHOLD_ROLE_CHILD", portion, age, allergies, allergiesSaid = true, dislikes });
        }
    }
}

internal static class Money
{
    public static async Task FillAsync(Household home, When when)
    {
        // Money opens only to those let in, and Alex is named in the settings as the first.
        var people = (await home.GetAsync("Alex", "v1/people"))["people"]!.AsArray();
        foreach (var name in (string[])["Alex", "Sam"])
        {
            var id = people.First(p => (string)p!["name"]! == name)!["id"];
            await home.PatchAsync("Alex", $"v1/people/{id}/access", new { changes = new Dictionary<string, bool> { ["prospera"] = true } });
        }

        await home.PostAsync("Alex", "prospera/v1/me:link", new { newDisplayName = "Alex" });
        await home.PostAsync("Sam", "prospera/v1/me:link", new { newDisplayName = "Sam" });
        var folder = Directory.CreateTempSubdirectory("made-up-").FullName;
        try
        {
            using var provider = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            using var server = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = home.Server, Timeout = TimeSpan.FromSeconds(60) };
            var told = new StringWriter();
            var code = await DemoProgram.RunAsync(new() { Command = "load", Server = home.Server, Authority = home.Provider, As = "Alex", Today = when.Today, Out = folder }, provider, server, told, CancellationToken.None);
            if (code != 0) throw new RefusedException(told.ToString());
            await SortAsync(home);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    /// <summary>What the invented household had left for later, as a tidy one would do it: its own transfers linked, and the shops it knows sorted.</summary>
    private static async Task SortAsync(Household home)
    {
        const string Api = "prospera/v1/";
        var linked = new HashSet<string>();
        foreach (var pair in (await home.GetAsync("Alex", Api + "transfers:suggest"))["suggestions"]!.AsArray())
        {
            var (one, other) = ((string)pair!["outgoing"]!["id"]!, (string)pair["incoming"]!["id"]!);
            if (!linked.Contains(one) && !linked.Contains(other)) await home.PostAsync("Alex", Api + "transfers", new { outId = one, inId = other });
            linked.UnionWith([one, other]);
        }

        var categories = (await home.GetAsync("Alex", Api + "categories"))["categories"]!.AsArray().ToDictionary(c => (string)c!["name"]!, c => (string)c!["id"]!);
        var unsorted = (await home.GetAsync("Alex", Api + "transactions?uncategorised=true&pageSize=100"))["transactions"]!.AsArray();
        foreach (var (category, shops) in new (string, string[])[]
        {
            ("Eating out", ["MILK AND MAGPIE", "HONEST TOASTIE BAR", "GRAPEVINE LOCAL", "SQ THE COPPER URN", "DUMPLING WEATHER", "THE CROOKED OAR"]), ("Clothing", ["NORTHERLY OUTFITTERS", "SOCK DRAWER MARLOW"]), ("Repairs", ["TRELLIS NURSERY"]),
            ("Gifts", ["PAPER LANTERN GIFTS"]), ("Hobbies", ["INKWELL BOOKS", "YARN HARBOUR", "VINYL HARVEST"]), ("Personal grooming", ["MARMALADE AND MOSS"]),
        })
        {
            var ids = unsorted.Where(t => shops.Contains((string?)t!["description"])).Select(t => (string)t!["id"]!).ToList();
            if (ids.Count > 0) await home.PostAsync("Alex", Api + "transactions:categorise", new { ids, categoryId = categories[category] });
        }
    }
}
