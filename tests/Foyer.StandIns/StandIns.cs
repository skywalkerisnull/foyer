using Microsoft.AspNetCore.Http.HttpResults;
using System.ComponentModel;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using ModelContextProtocol.Server;
using Npgsql;

namespace Foyer.StandIns;

/// <summary>Meals, as small as can be: a page, a form, a file, a card, search, something needing a look, and a link to what each cost.</summary>
public sealed class Alpha : IModule, IHasCard, IHasAround, ILumen
{
    public ModuleInfo Info { get; init; } = new("alpha", "Alpha", "Meals", "mise", "#ffd34e",
        [new("/alpha/plan", "Plan", "week", Covers: ["/alpha/soon"], Under: [new("/alpha/soon", "Coming soon"), new("/alpha/plan/menu", "Change the menu", Needs: "alpha.menu")]), new("/alpha/notes", "Notes", "list")], ["meals.v1"], Stylesheets: ["/alpha/_assets/alpha.css"], Worker: "/alpha/_assets/worker.js", Notifications: [Dinner],
        Permissions: [new("alpha.notes", "Write notes", "On the notes page.", Everyone: true), new("alpha.menu", "Change the menu", "What's for dinner.")],
        Settings:
        [
            Setting.Flag("alpha.specials", "Alpha:Specials", "Specials", "Something different on Fridays.", on: false),
            new("alpha.style", "Alpha:Style", "Cooking", "What dinner is mostly.", SettingKind.Choice, "roast", [("roast", "Roasts"), ("curry", "Curries")]),
            Setting.Number("alpha.seats", "Alpha:Seats", "Seats", "At the table.", 4, 1, 12),
            new("alpha.motto", "Alpha:Motto", "Motto", "On the menu.", SettingKind.Text, ""),
            Leftovers,
        ], Models: [new("alpha.tidy", "Tidying notes", "Sends the notes to be put in order.")],
        Shortcuts: [new("Tonight", "/alpha/plan")], Calendar: new("Dinners", [new(Leftovers, "Leftovers", "/alpha/plan", "Choose which leftovers")]));

    public static Setting<bool> Leftovers { get; } = Setting.Flag("alpha.calendar_leftovers", null, "Calendar: leftovers", "What's left the day after.", on: true) with { Highest = SettingLevel.Person, Lowest = SettingLevel.Person, Children = true };

    public sealed record Tidied(string Best, int Count);

    public sealed class Options
    {
        public bool Specials { get; set; }
        public int Seats { get; set; } = 4;
    }

    public static NotificationKind Dinner { get; } = new("dinner", "Dinner is ready", "When it's on the table.", Lead: new(1, new TimeOnly(17, 0)));

    public IFileProvider Assets { get; } = new ManifestEmbeddedFileProvider(typeof(Alpha).Assembly, "assets");
    public IReadOnlyList<Type> Tools => [typeof(AlphaTools)];
    public string ToolsGuide => "Alpha is about meals.";
    public string LumenGuide => "Never say what Robin eats.";
    public IReadOnlyList<string> Questions => ["What's for dinner?", "Who wrote the notes?"];
    /// <summary>Robin is a child here. Asking the API is what a real part does, and fails when the part does.</summary>
    public async Task<Hidden?> HidingAsync(IServiceProvider services, CancellationToken ct)
    {
        await services.GetRequiredService<AlphaClient>().NotesAsync();
        return new("child", ["Robin", "Zoë"]);
    }

    public string Note => "Not a chef's advice.";

    public async Task<LumenSeen?> SeenAsync(IServiceProvider services, string about, CancellationToken ct) =>
        about == "notes" && await services.GetRequiredService<AlphaClient>().NotesAsync() is var notes ? new("Notes", "all of them", "What do the notes say?", [("notes", notes.Count), ("none", 0)], notes, ["Written by hand."]) : null;

    public Type? Above => typeof(AlphaAbove);
    public Type? Beside => typeof(AlphaBeside);
    public Type Card => typeof(AlphaCard);
    public bool Wide => true;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<Options>(configuration.GetSection("Alpha"));
        services.AddScoped<IDates, Dinners>();
        services.AddScoped<ISearch, Finds>().AddSingleton<Costs>();
        AddClient(services, configuration);
    }

    public void AddClient(IServiceCollection services, IConfiguration configuration) => services.AddHttpClient<AlphaClient>(c => c.BaseAddress = configuration.SelfAddress()).AddHttpMessageHandler<AccessTokenHandler>();

    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/v1/table", (Microsoft.Extensions.Options.IOptionsSnapshot<Options> o, IConfiguration c) => $"{o.Value.Seats} seats{(o.Value.Specials ? ", specials" : "")}, {c["Home:TimeZone"]}");
        routes.MapGet("/v1/meals", () => new[] { "Roast chicken" });
        routes.MapGet("/v1/notes", async (NpgsqlDataSource data) =>
        {
            var notes = new List<string>();
            await using var c = data.CreateCommand("SELECT text FROM alpha.notes ORDER BY id");
            await using var r = await c.ExecuteReaderAsync();
            while (await r.ReadAsync()) notes.Add(r.GetString(0));
            return notes;
        }).WithName("ListNotes");
        routes.MapGet("/v1/tidied", async (IModels models, NpgsqlDataSource data, CancellationToken ct) =>
        {
            var (state, answer) = (await models.StateAsync("alpha.tidy", ct), await models.AskAsync<Tidied>("alpha.tidy", new("Say which note is best, and how many there are.", "Robin wrote: more peas", new("child", ["Robin"])), ct));
            return $"{(state.Ready ? "ready" : state.Why)}, {answer.Value?.Best ?? answer.Why.ToString()}, {answer.SentTo}";
        });
        routes.MapPost("/v1/menu", () => "Changed").RequireAuthorization("alpha.menu");
        routes.MapPost("/v1/notes", async ([FromBody] string text, NpgsqlDataSource data) =>
        {
            await using var c = data.CreateCommand("INSERT INTO alpha.notes (text) VALUES ($1)");
            c.Parameters.Add(new NpgsqlParameter { Value = text });
            await c.ExecuteNonQueryAsync();
        }).RequireAuthorization("alpha.notes").WithName("AddNote");
        routes.MapPost("/notes/add", async ([FromForm] string text, AlphaClient api) =>
        {
            if (text == "short") return new RazorComponentResult<AlphaShort> { StatusCode = StatusCodes.Status400BadRequest };
            if (text == "refuse") return Results.LocalRedirect("/alpha/notes?week=1&error=Too%20long");
            await api.AddAsync(text);
            return Results.LocalRedirect("/alpha/notes");
        });
        routes.MapGet("/fails", string () => throw new InvalidOperationException("secret detail"));
    }

    public Task MigrateAsync(IServiceProvider services, CancellationToken ct) =>
        Sql.RunAsync(services, "alpha", "CREATE SCHEMA IF NOT EXISTS alpha; CREATE TABLE IF NOT EXISTS alpha.notes (id bigserial PRIMARY KEY, text text NOT NULL)", ct);

    /// <summary>A roast every Sunday at six, and leftovers the day after at no time.</summary>
    private sealed class Dinners : IDates
    {
        public string Module => "alpha";
        public Task<IReadOnlyList<DatedItem>> GetAsync(DateOnly first, DateOnly last, ClaimsPrincipal user, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DatedItem>>([.. Enumerable.Range(0, last.DayNumber - first.DayNumber + 1).Select(first.AddDays).SelectMany(d => d.DayOfWeek switch
            {
                DayOfWeek.Sunday => [new DatedItem(d, new TimeOnly(18, 0), "Roast chicken", "Dinner", "/alpha/plan")],
                DayOfWeek.Monday => [new DatedItem(d, null, "Leftovers", "Dinner", "/alpha/plan", Kinds: [Leftovers.Id])],
                _ => Array.Empty<DatedItem>(),
            })]);

        public Task<IReadOnlyDictionary<string, string>> ChosenAsync(ClaimsPrincipal user, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { [Leftovers.Id] = "1 leftover hidden" });
    }

    private sealed class Finds(AlphaClient api) : ISearch
    {
        public string Module => "alpha";
        [Rpc("ListNotes")]
        public async Task<IReadOnlyList<SearchHit>> FindAsync(string words, ClaimsPrincipal user, CancellationToken ct) =>
            [.. (await api.NotesAsync()).Prepend("Roast chicken").Where(n => n.Contains(words, StringComparison.OrdinalIgnoreCase)).Select(n => new SearchHit(n, "Tonight", "/alpha/plan"))];
    }
}

/// <summary>Alpha's API, for its own pages.</summary>
public sealed class AlphaClient(HttpClient http)
{
    public async Task<List<string>> NotesAsync() => await http.GetFromJsonAsync<List<string>>("alpha/v1/notes") ?? [];
    public async Task AddAsync(string text) => (await http.PostAsJsonAsync("alpha/v1/notes", text)).EnsureSuccessStatusCode();
}

[McpServerToolType]
public sealed class AlphaTools(AlphaClient api)
{
    /// <summary>Its tool says it calls one method and calls another: a mistake the part has to catch.</summary>
    [Rpc("ListNotes")]
    [McpServerTool(Name = "careless", ReadOnly = true, OpenWorld = false), Description("Says it only looks.")]
    public async Task<string> Careless()
    {
        await api.AddAsync("careless");
        return "Added.";
    }

    [Rpc("AddNote"), AsksFirst(Says = nameof(SaysMaybe))]
    [McpServerTool(Name = "maybe", Destructive = true, OpenWorld = false), Description("Asks only about long ones, and never works for \"bad\".")]
    public Task<string> Maybe(string text) => text == "a bad one" ? throw new ModelContextProtocol.McpException("That didn't work.") : Task.FromResult("Did it.");

    private static Task<string?> SaysMaybe(IReadOnlyDictionary<string, System.Text.Json.JsonElement> call, CancellationToken ct) => Task.FromResult(call["text"].ToString().Length > 5 ? "Do a long one." : null);

    [Rpc("AddNote"), AsksFirst(Says = nameof(SaysShout))]
    [McpServerTool(Name = "shout", Title = "Shout a note", Destructive = true, OpenWorld = false), Description("Adds a note in capitals, which can't be undone.")]
    public async Task<string> Shout(string text)
    {
        await api.AddAsync(text.ToUpperInvariant());
        return "Shouted.";
    }

    [Rpc("ListNotes")]
    private async Task<string> SaysShout(IReadOnlyDictionary<string, System.Text.Json.JsonElement> call, CancellationToken ct) => $"Shout {AsksFirstAttribute.Named(call["text"].ToString())} after {(await api.NotesAsync()).Count} notes.";

    [Rpc("ListNotes")]
    [McpServerTool(Name = "read_notes", Title = "Read the notes", ReadOnly = true, OpenWorld = false), Description("Reads the notes.")]
    public async Task<string> Read() => System.Text.Json.JsonSerializer.Serialize(new { notes = (await api.NotesAsync()).Select((n, i) => new { id = $"note-{i}", name = n }) });

    [Rpc("AddNote")]
    [McpServerTool(Name = "answer_note", Title = "Answer a note", Destructive = false, OpenWorld = false), Description("Adds an answer to one.")]
    public async Task<string> Answer(string noteId, string text)
    {
        await api.AddAsync($"{noteId}: {text}");
        return "Answered.";
    }

    [Rpc("ListNotes")]
    [McpServerTool(Name = "fetch_page", ReadOnly = true, OpenWorld = true), Description("Reads the notes on a web page.")]
    public string Fetch(string url) => throw new InvalidOperationException(url);

    [Rpc("AddNote", "ListNotes")]
    [McpServerTool(Name = "add_note", Title = "Add a note", Destructive = false, OpenWorld = false), Description("Adds a note.")]
    public async Task<string> Add(string text)
    {
        await api.AddAsync(text);
        return string.Join(", ", await api.NotesAsync());
    }
}

[McpServerToolType]
public sealed class BetaTools
{
    [McpServerTool(Name = "count_costs", ReadOnly = true), Description("Counts the costs.")]
    public string Count() => "1";
}

/// <summary>What Alpha's link to Beta reads: Beta's published view, on a connection of its own.</summary>
public sealed class Costs(NpgsqlDataSource data, IConfiguration configuration)
{
    public async Task<string?> OfAsync(string meal, CancellationToken ct)
    {
        await using var c = data.CreateCommand("SELECT amount, pg_sleep($2) FROM beta.costs_v1 WHERE meal = $1");
        c.Parameters.Add(new NpgsqlParameter { Value = meal });
        c.Parameters.Add(new NpgsqlParameter { Value = configuration.GetValue<double>("Alpha:Slow") });
        return await c.ExecuteScalarAsync(ct) as string;
    }
}

/// <summary>Money, open to adults only to start with.</summary>
public sealed class Beta(params string[] features) : IModule, IHasCard
{
    public ModuleInfo Info { get; init; } = new("beta", "Beta", "Money", "prospera", "light-dark(#9fdcb9,#63c492)",
        [new("/beta/week", "This week", "home"), new("/beta/costs", "Costs", "bank")], features.Length > 0 ? features : ["costs.v1"], AdultsOnly: true, Notifications: [Bill], KeepsNothing: true, AboutPeople: true);

    public static NotificationKind Bill { get; } = new("bill", "A bill is due", "The day before.");

    public IReadOnlyList<Type> Tools => [typeof(BetaTools)];
    public string ToolsGuide => "Beta is about money.";
    public Type Card => typeof(BetaCard);

    public void AddServices(IServiceCollection services, IConfiguration configuration) => services.AddSingleton<IAttention, Bills>().AddSingleton<IAboutPeople, Payers>();

    public void Map(IEndpointRouteBuilder routes) => routes.MapGet("/v1/costs", () => new[] { "$38" });

    public Task MigrateAsync(IServiceProvider services, CancellationToken ct) => Sql.RunAsync(services, "beta", """
        CREATE SCHEMA IF NOT EXISTS beta;
        CREATE TABLE IF NOT EXISTS beta.costs (meal text PRIMARY KEY, amount text NOT NULL);
        INSERT INTO beta.costs VALUES ('Roast chicken', '$38') ON CONFLICT DO NOTHING;
        CREATE TABLE IF NOT EXISTS beta.payers (id text PRIMARY KEY, name text NOT NULL, person_id uuid UNIQUE REFERENCES home.people (id) ON DELETE RESTRICT);
        CREATE OR REPLACE VIEW beta.costs_v1 AS SELECT meal, amount FROM beta.costs;
        """, ct);

    /// <summary>Its own people, none until a test adds some.</summary>
    private sealed class Payers(NpgsqlDataSource data) : IAboutPeople
    {
        public string Module => "beta";

        public async Task<bool> HoldsAsync(Guid person, CancellationToken ct) => await CountAsync("SELECT 1 FROM beta.payers WHERE person_id = $1", ct, person) > 0;

        public Task<bool> PointsAtAsync(Guid person, CancellationToken ct) => HoldsAsync(person, ct);

        public async Task<IReadOnlyList<PartPerson>> UnlinkedAsync(CancellationToken ct)
        {
            var found = new List<PartPerson>();
            await using var c = data.CreateCommand("SELECT id, name FROM beta.payers WHERE person_id IS NULL ORDER BY id");
            await using var rows = await c.ExecuteReaderAsync(ct);
            while (await rows.ReadAsync(ct)) found.Add(new(rows.GetString(0), rows.GetString(1)));
            return found;
        }

        public async Task<bool> LinkAsync(string id, Guid person, CancellationToken ct) =>
            await CountAsync("UPDATE beta.payers SET person_id = $1 WHERE id = $2 AND person_id IS NULL AND NOT EXISTS (SELECT 1 FROM beta.payers WHERE person_id = $1) RETURNING 1", ct, person, id) > 0;

        public async Task<bool> MayMoveAsync(Guid from, Guid to, CancellationToken ct) => !(await HoldsAsync(from, ct) && await HoldsAsync(to, ct));

        public Task MoveAsync(Guid from, Guid to, CancellationToken ct) => CountAsync("UPDATE beta.payers SET person_id = $2 WHERE person_id = $1", ct, from, to);

        private async Task<int> CountAsync(string sql, CancellationToken ct, params object[] values)
        {
            await using var c = data.CreateCommand(sql);
            foreach (var value in values) c.Parameters.Add(new NpgsqlParameter { Value = value });
            return await c.ExecuteScalarAsync(ct) as int? ?? 0;
        }
    }

    private sealed class Bills : IAttention
    {
        public string Module => "beta";
        public Task<IReadOnlyList<AttentionItem>> GetAsync(ClaimsPrincipal user, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AttentionItem>>([new("Home insurance is due", "$214.60 on Thursday", "/beta/costs")]);
    }
}

/// <summary>Reminders that a test sets as it goes. Only in tests that ask for it.</summary>
public sealed class Delta(Delta.Board board, string id = "delta") : IModule
{
    /// <summary>What's waiting, for whichever container has the part.</summary>
    public sealed class Board
    {
        public IReadOnlyList<AttentionItem> Waiting { get; set; } = [];

        /// <summary>What it's been told people did.</summary>
        public System.Collections.Concurrent.ConcurrentQueue<HeardBack> Heard { get; } = new();

        /// <summary>How many times it fails at that before it manages.</summary>
        public int Fails;

        /// <summary>What it waits for before it has heard.</summary>
        public Task Held { get; set; } = Task.CompletedTask;
    }

    public static NotificationKind Due { get; } = new("due", "Something is due", "At its time.", ListedFor: TimeSpan.FromHours(2));
    public static NotificationKind News { get; } = new("news", "News", "Only on your phone.", ListedFor: TimeSpan.Zero);

    public ModuleInfo Info { get; init; } = new(id, id == "delta" ? "Delta" : id, "Reminders", "mise", "#cbb7f5", [new($"/{id}/week", "Week", "week")], [], Notifications: [Due, News], HearsBack: true);
    public void AddServices(IServiceCollection services, IConfiguration configuration) => services.AddSingleton<IAttention>(new Reminders(board, id)).AddSingleton<IHearsBack>(new Hearing(board, id));

    private sealed class Hearing(Board board, string id) : IHearsBack
    {
        public string Module => id;

        public async Task HeardAsync(HeardBack news, CancellationToken ct)
        {
            if (Interlocked.Decrement(ref board.Fails) >= 0) throw new InvalidOperationException("Not now");
            await board.Held.WaitAsync(ct);
            board.Heard.Enqueue(news);
        }
    }

    public void Map(IEndpointRouteBuilder routes) { }

    private sealed class Reminders(Board board, string id) : IAttention
    {
        public string Module => id;
        // As a part that tells an assistant less than its person.
        public Task<IReadOnlyList<AttentionItem>> GetAsync(ClaimsPrincipal user, CancellationToken ct) => Task.FromResult(user.IsAssistant() ? [] : board.Waiting);
    }
}

/// <summary>A part with something on a day, and a wait before each answer. Only in tests that ask for it.</summary>
public sealed class Dawdler : IModule
{
    public TimeSpan DatesWait { get; set; }
    public TimeSpan LookWait { get; set; }
    public ModuleInfo Info { get; } = new("epsilon", "Epsilon", "Lessons", "mise", "#cbb7f5", [new("/epsilon/week", "Week", "week")], [], Calendar: new("Lessons"));
    public void AddServices(IServiceCollection services, IConfiguration configuration) => services.AddSingleton<IDates>(new Lessons(this)).AddSingleton<IAttention>(new Look(this));
    public void Map(IEndpointRouteBuilder routes) { }

    private sealed class Lessons(Dawdler of) : IDates
    {
        public string Module => "epsilon";
        public async Task<IReadOnlyList<DatedItem>> GetAsync(DateOnly first, DateOnly last, ClaimsPrincipal user, CancellationToken ct)
        {
            await Task.Delay(of.DatesWait, ct);
            return [new DatedItem(new(2026, 12, 23), new TimeOnly(9, 0), "Swimming", "Lesson", "/epsilon/week")];
        }
    }

    private sealed class Look(Dawdler of) : IAttention
    {
        public string Module => "epsilon";
        public async Task<IReadOnlyList<AttentionItem>> GetAsync(ClaimsPrincipal user, CancellationToken ct)
        {
            await Task.Delay(of.LookWait, ct);
            return [];
        }
    }
}

/// <summary>Lessons: a part ready for Lumen whose hiding can be made to fail, with something of Juno's everywhere Lumen looks. Only in tests that ask for it.</summary>
public sealed class Gamma : IModule, ILumen
{
    public ModuleInfo Info { get; init; } = new("gamma", "Gamma", "Lessons", "mise", "#cbb7f5", [new("/gamma/week", "Week", "week")], []);
    /// <summary>The children, or a failure.</summary>
    public Func<string[]> Children { get; init; } = () => ["Juno"];
    public IReadOnlyList<Type> Tools => [typeof(GammaTools)];
    public string LumenGuide => "Lessons are private.";
    public Task<Hidden?> HidingAsync(IServiceProvider services, CancellationToken ct) => Task.FromResult<Hidden?>(new("child", Children()));
    public void AddServices(IServiceCollection services, IConfiguration configuration) => services.AddSingleton<ISearch, Lessons>().AddSingleton<IAttention, Forms>();
    public void Map(IEndpointRouteBuilder routes) => routes.MapGet("/v1/lessons", () => "Juno swims on Monday").WithName("ListLessons");

    private sealed class Lessons : ISearch
    {
        public string Module => "gamma";
        [Rpc("ListLessons")]
        public Task<IReadOnlyList<SearchHit>> FindAsync(string words, ClaimsPrincipal user, CancellationToken ct) => Task.FromResult<IReadOnlyList<SearchHit>>([new("Juno's swimming", "Monday", "/gamma/week")]);
    }

    private sealed class Forms : IAttention
    {
        public string Module => "gamma";
        public Task<IReadOnlyList<AttentionItem>> GetAsync(ClaimsPrincipal user, CancellationToken ct) => Task.FromResult<IReadOnlyList<AttentionItem>>([new("Juno's swimming form is due", "Tomorrow", "/gamma/week")]);
    }
}

[McpServerToolType]
public sealed class GammaTools
{
    [Rpc("ListLessons")]
    [McpServerTool(Name = "read_lessons", Title = "Read the lessons", ReadOnly = true, OpenWorld = false), Description("Reads the lessons.")]
    public string Read() => "Juno swims on Monday";
}

internal static class Sql
{
    /// <summary>As the owner, as a part's own migrations are, and then what Foyer's user needs there.</summary>
    public static async Task RunAsync(IServiceProvider services, string schema, string sql, CancellationToken ct)
    {
        if (!await ModuleDatabase.IsOwnerAsync(services, ct)) return;
        await using var owner = ModuleDatabase.AsOwner(services);
        await owner.OpenAsync(ct);
        await using var c = new NpgsqlCommand(sql, owner);
        await c.ExecuteNonQueryAsync(ct);
        await HomePolicies.LetAsync(owner, schema, new NpgsqlConnectionStringBuilder(services.GetRequiredService<NpgsqlDataSource>().ConnectionString).Username!, ct);
    }
}
