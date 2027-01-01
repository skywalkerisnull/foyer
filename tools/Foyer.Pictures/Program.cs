using System.Runtime.InteropServices;
using Foyer.Host;
using Foyer.MadeUp;
using Foyer.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Playwright;

namespace Foyer.Pictures;

/// <summary>Starts a Foyer, fills it, and takes the pictures: scripts/screenshots.sh starts what it needs and says how.</summary>
internal static class Program
{
    private const string Here = "http://localhost:5630/", SignIn = "http://localhost:5632/foyer", Database = "Host=127.0.0.1;Port=5631;Username=postgres;Password=pictures;Database=foyer", Browser = "ws://127.0.0.1:5633/pictures";
    private static readonly TimeSpan Settled = TimeSpan.FromMilliseconds(600);

    private static async Task<int> Main(string[] args)
    {
        var (folder, keys, wanted) = (args[0], args[1], args[2..]);
        var shots = Shots.All.Where(s => wanted.Length == 0 || wanted.Any(w => s.Name.Contains(w, StringComparison.Ordinal))).ToList();
        var gateway = new MockGateway { Aliases = ["made-up"] };
        await using var foyer = await StartAsync(keys, gateway);

        var home = new Household(new Uri(Here), new Uri(SignIn));
        await home.CheckAsync();
        var when = new When(TimeProvider.System);
        await FillAsync(home, when);
        var ids = await FindAsync(home, when, gateway);

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectAsync(Browser, new() { ExposeNetwork = "<loopback>" });
        var fine = true;
        foreach (var group in shots.GroupBy(s => (s.Who, s.Phone, s.Dark, s.Pizza)).OrderBy(g => g.Key.Pizza))
        {
            Clock.Set(when.At(0, "17:40"));
            if (group.Key.Pizza && !ids.ContainsKey("pizza")) await Pizzas.PlanAsync(home, when, ids);
            await using var context = await browser.NewContextAsync(new()
            {
                ViewportSize = new() { Width = group.Key.Phone ? 390 : 1280, Height = 844 }, DeviceScaleFactor = group.Key.Phone ? 2 : 1.5f, ColorScheme = group.Key.Dark ? ColorScheme.Dark : ColorScheme.Light, HasTouch = group.Key.Phone, IsMobile = group.Key.Phone,
                Locale = "en-AU", TimezoneId = "Australia/Brisbane", ReducedMotion = ReducedMotion.Reduce, ServiceWorkers = ServiceWorkerPolicy.Block,
            });
            await context.RouteAsync(url => !new Uri(url).IsLoopback, route => route.AbortAsync());
            var page = await context.NewPageAsync();
            await page.Clock.SetFixedTimeAsync(when.At(0, "17:40").UtcDateTime);
            await page.GotoAsync(Here);
            await page.Locator("input[name=username]").FillAsync(group.Key.Who);
            await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
            await page.Locator("#me").WaitForAsync();
            foreach (var shot in group)
            {
                Clock.Set(when.At(0, "17:40"));
                await page.SetViewportSizeAsync(shot.Size.Width, shot.Size.Height);
                var path = ids.Aggregate(shot.Path, (p, id) => p.Replace("{" + id.Key + "}", id.Value, StringComparison.Ordinal));
                var answer = await page.GotoAsync(Here + path, new() { WaitUntil = WaitUntilState.Load });
                if (answer?.Ok != true) Console.Error.WriteLine($"{shot.Name}: {path} answered {answer?.Status}.");
                fine &= answer?.Ok == true;
                if (shot.First is { } first) await first(page);
                await page.EvaluateAsync("document.fonts.ready");
                if (shot.Look is { } look) await page.Locator(look).First.EvaluateAsync("(e, above) => { e.style.scrollMarginTop = above + 'px'; e.scrollIntoView({ block: 'start', behavior: 'instant' }); }", shot.Above);
                await Task.Delay(Settled);
                var size = await TakeAsync(page, Path.Combine(folder, Shots.FileOf(shot)), shot.Size, shot.Phone ? 2 : 1.5);
                Console.WriteLine($"{shot.Name}: {size / 1024} KB");
            }
        }

        if (Environment.GetEnvironmentVariable("HOLD") is { Length: > 0 })
        {
            Console.WriteLine($"Still running at {Here}. Ctrl+C ends it.");
            await foyer.WaitForShutdownAsync();
        }

        await foyer.StopAsync();
        return fine ? 0 : 1;
    }

    private static async Task<WebApplication> StartAsync(string keys, MockGateway gateway)
    {
        var app = FoyerApp.Create(
        [
            "--environment=Testing", "--urls=" + Here.TrimEnd('/'), "--Self:BaseUrl=" + Here, "--Self:FrontUrl=" + Here, "--Modules=foyer,mise,prospera,potager,tablinum,feeding", "--ConnectionStrings:foyer=" + Database, "--DataProtection:KeysPath=" + keys, "--Files:Folder=" + Path.Combine(keys, "files"),
            "--Auth:Authority=" + SignIn, "--Auth:RequireHttpsMetadata=false", "--Home:FirstIn=Alex,Sam", "--Home:RateRequests=12000", "--Coles:Enabled=false", "--Logging:LogLevel:Default=Warning",
            "--Lumen:LiteLlm:BaseUrl=http://gateway.example:4000", "--Lumen:LiteLlm:ApiKey=" + MockGateway.Key, "--Lumen:LiteLlm:DefaultModel=made-up", "--Lumen:SentTo=A model on your own computer",
        ], [new global::Mise.Server.MiseModule(), new global::Prospera.Server.ProsperaModule(), new global::Feeding.Module.FeedingModule(), new global::Potager.PotagerModule(), new global::Tablinum.TablinumModule()],
            services => services.AddSingleton<IHttpMessageHandlerBuilderFilter>(new Outside(gateway)));
        await app.StartFoyerAsync();
        return app;
    }

    private static async Task FillAsync(Household home, When when)
    {
        // Where home is comes first, as the garden goes by the weather there.
        await home.PutAsync("Alex", "v1/weather/place", new { latitude = -30.05, longitude = 150.04, town = "Mallee Hollow", elevationM = 412, climate = "CLIMATE_SUBTROPICAL" });
        await MadeUpProgram.FillAsync(home, when, Console.Out);
        await home.PostAsync("Alex", "v1/calendars", new { address = "https://calendars.example/alex.ics", name = "Alex", sharing = "CALENDAR_SHARING_FULL" });
        await home.PostAsync("Sam", "v1/calendars", new { address = "https://calendars.example/sam.ics", name = "Sam", sharing = "CALENDAR_SHARING_FULL" });
        await Kitchen.CookAsync(home, when, Clock.Set);
        // The clock has jumped, and a part that hasn't been heard from for a while isn't there until it says so again.
        Clock.Set(when.At(0, "17:40"));
        await Task.Delay(TimeSpan.FromSeconds(8));
    }

    /// <summary>What to put in the pages' addresses, and Lumen asked its one question.</summary>
    private static async Task<Dictionary<string, string>> FindAsync(Household home, When when, MockGateway gateway)
    {
        async Task<string> IdAsync(string path, string list, string name, string called) =>
            (string)(await home.GetAsync("Alex", path))[list]!.AsArray().First(i => (string?)i![name] == called)!["id"]!;
        var ids = new Dictionary<string, string>
        {
            ["cook"] = (string)(await home.GetAsync("Alex", "mise/v1/cook-sessions"))["sessions"]!.AsArray()[0]!["id"]!,
            ["recipe"] = await IdAsync("mise/v1/recipes?pageSize=100", "recipes", "title", "Lemon and thyme chicken"), ["thing"] = await IdAsync("tablinum/v1/things", "things", "name", "Dishwasher"),
        };

        // Alex has seen to most of the money, so the rest of the house has room on the list.
        var seen = (await home.GetAsync("Alex", "v1/attention"))["items"]!.AsArray().Where(a => (string)a!["part"]! == "prospera" && !((string)a["title"]!).StartsWith("Eating out", StringComparison.Ordinal)).Select(a => (string)a!["key"]!).ToList();
        await home.PostAsync("Alex", "v1/attention:clear", new { keys = seen });

        await home.PostAsync("Alex", "v1/model-parts/mise:agree", new { sentTo = "A model on your own computer", agreed = true });
        var curry = await IdAsync("mise/v1/recipes?pageSize=100", "recipes", "title", "Chickpea curry");
        gateway.Does = (_, found) => found switch
        {
            0 => new(Asks: [("get_week", new { date = when.Day(2) })]),
            1 => new(Asks: [("list_pantry", new { })]),
            2 => new(Asks: [("search_recipes", new { })]),
            3 => new(Asks: [("plan_meal", new { date = when.Day(8), meal = "Dinner", recipeId = curry })]),
            _ => new("Next Friday has nothing planned, and Saturday is still being voted on.\n\n**Chickpea curry** suits it: the chickpeas, tomatoes and rice are in the pantry already, so there's little to buy.\n\nI've drafted it below."),
        };
        ids["lumen"] = (string)(await home.PostAsync("Alex", "v1/lumen/questions", new { text = "Which night has no dinner yet?", part = "mise" }))["conversationId"]!;
        for (var i = 0; i < 60 && (string?)(await home.GetAsync("Alex", "v1/lumen/conversations/" + ids["lumen"]))["conversation"]?["state"] == "LUMEN_STATE_ANSWERING"; i++) await Task.Delay(500);
        return ids;
    }

    /// <summary>What's on the screen, as WebP. The browser writes no details of the picture into it, and it's written again less finely until it's small enough.</summary>
    private static async Task<int> TakeAsync(IPage page, string file, ViewportSize size, double scale)
    {
        var tools = await page.Context.NewCDPSessionAsync(page);
        byte[] picture = [];
        foreach (var quality in (int[])[88, 78, 68, 55])
        {
            var taken = await tools.SendAsync("Page.captureScreenshot", new() { ["format"] = "webp", ["quality"] = quality, ["clip"] = new { x = 0, y = 0, width = size.Width, height = size.Height, scale } });
            picture = Webp.Bare(taken!.Value.GetProperty("data").GetBytesFromBase64());
            if (picture.Length < 240 * 1024) break;
        }

        await tools.DetachAsync();
        await File.WriteAllBytesAsync(file, picture);
        return picture.Length;
    }
}

/// <summary>What time this program thinks it is, through clock.c.</summary>
internal static class Clock
{
    private static readonly nint SetNow = NativeLibrary.GetExport(NativeLibrary.Load(Environment.GetEnvironmentVariable("PICTURES_CLOCK") ?? throw new InvalidOperationException("Run scripts/screenshots.sh.")), "set_now");

    public static unsafe void Set(DateTimeOffset now) => ((delegate* unmanaged<long, void>)SetNow)(now.ToUnixTimeSeconds());
}
