using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

namespace Foyer;

/// <summary>
/// One part of Foyer: its pages, API, tables and background work. The same module runs beside the others in one container or
/// alone in its own, and can't tell which. Its pages write their full address (<c>@page "/mise/plan"</c>).
/// </summary>
public interface IModule
{
    ModuleInfo Info { get; }

    /// <summary>Where its pages are.</summary>
    Assembly Pages => GetType().Assembly;

    /// <summary>Its stylesheets, scripts and pictures, served from <c>/{id}/_assets/</c>; null when it has none.</summary>
    IFileProvider? Assets => null;

    void AddServices(IServiceCollection services, IConfiguration configuration);

    /// <summary>Its API and form posts. <paramref name="routes"/> already starts with <c>/{id}</c>.</summary>
    void Map(IEndpointRouteBuilder routes);

    /// <summary>
    /// What an assistant can do in it: classes of MCP tools, offered at <c>/mcp</c> to people who can open the part. They run in the
    /// front, wherever the part runs, so a tool uses only what <see cref="AddClient"/> adds: the part's API, called as the person asking.
    /// </summary>
    IReadOnlyList<Type> Tools => [];

    /// <summary>What an assistant should know before using them.</summary>
    string? ToolsGuide => null;

    /// <summary>The client of its own API. Added where the part runs, and in the front.</summary>
    void AddClient(IServiceCollection services, IConfiguration configuration) { }

    /// <summary>What of its tables isn't in a home's own copy of its records, and why. All the rest is, without it saying so.</summary>
    IReadOnlyList<KeptBack> KeptBack => [];

    /// <summary>Brings its own schema up to date, and no other. Runs before the container answers.</summary>
    Task MigrateAsync(IServiceProvider services, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>What the rest of Foyer knows about a part, wherever it runs.</summary>
/// <param name="Id">The first piece of its addresses, its schema's name and its name in settings.</param>
/// <param name="About">A word or two under its name in the switcher: "Food".</param>
/// <param name="Icon">A name from the shell's icons.</param>
/// <param name="Colour">Its tile, as a CSS colour. Dark ink is written on it in both themes.</param>
/// <param name="Tabs">Its own tabs. The first is where the switcher goes.</param>
/// <param name="Features">What it publishes for other parts to link to, each with a version: "costs.v1".</param>
/// <param name="OwnStyles">True while its pages still bring their own look: the shell's styles for page content then stop at its edge.</param>
/// <param name="PicturesFrom">Other sites its pages show pictures from: "productimages.example.com".</param>
/// <param name="SharedTo">Where a page shared to the installed app goes, as <c>?title=&amp;text=&amp;url=</c>. A GET, so it saves nothing. One part can have it.</param>
/// <param name="Shortcuts">Pages reached by holding the installed app's icon, on phones that have that. Everyone's are the same, whatever they may open.</param>
/// <param name="Worker">A script of its rules for being used without a connection, for the service worker (js/sw.js says what's in one).</param>
/// <param name="Notifications">What it tells people's phones about, sent through <see cref="INotifier"/>. Each is a switch on the notifications page.</param>
/// <param name="Permissions">What can be given to a person or taken away. Few, and named for what someone would say. Each is a policy by its id.</param>
/// <param name="Settings">What the household decides about it, features turned on or off among them. Each is a line on the settings page.</param>
/// <param name="Switches">Its features: what the household can turn off, some of them for one child or whatever it looks after. (<paramref name="Features"/> is what it publishes.)</param>
/// <param name="AdultsOnly">Who may open it until an adult says otherwise in Settings.</param>
/// <param name="StartsClosed">Nobody opens it until they're let in, adults too. Someone the server's <c>Home:FirstIn</c> names lets themselves in; after that only an adult who's in lets in others.</param>
/// <param name="NoChildren">It turns children away itself, so letting one in isn't offered.</param>
/// <param name="KeepsNothing">True when nothing of it may be kept on a device: the Home saved for being without a connection leaves out its card and what needs a look.</param>
/// <param name="AboutPeople">True when it registers an <see cref="IAboutPeople"/>. Without it, the pages that remove someone or make two one say that it stays as it is.</param>
/// <param name="HearsBack">True when it registers an <see cref="IHearsBack"/>.</param>
/// <param name="Ongoing">Addresses a page keeps asking for as long as it's open, so that whoever watches isn't cut off: they aren't counted in how fast someone's requests may come.</param>
/// <param name="OnADay">What can be added to it from a day in the calendar.</param>
/// <param name="Models">What it asks a language model for (<see cref="IModels"/>), besides Lumen.</param>
/// <param name="Plain">What it is to someone who has never heard its name, for setting Foyer up. Without it, its name and <paramref name="About"/> do.</param>
/// <param name="Calendar">What it puts on the calendar with <see cref="IDates"/>, so that each person can leave it out of theirs.</param>
public sealed record ModuleInfo(string Id, string Name, string About, string Icon, string Colour, IReadOnlyList<Tab> Tabs,
    IReadOnlyList<string> Features, bool AdultsOnly = false, IReadOnlyList<string>? Stylesheets = null, IReadOnlyList<string>? Scripts = null, bool OwnStyles = false,
    IReadOnlyList<string>? PicturesFrom = null, string? SharedTo = null, string? Worker = null, IReadOnlyList<NotificationKind>? Notifications = null,
    IReadOnlyList<Permission>? Permissions = null, IReadOnlyList<Setting>? Settings = null, bool KeepsNothing = false, bool StartsClosed = false, bool NoChildren = false,
    IReadOnlyList<Feature>? Switches = null, IReadOnlyList<ModelUse>? Models = null, bool HearsBack = false,
    IReadOnlyList<Shortcut>? Shortcuts = null, IReadOnlyList<string>? Ongoing = null, IReadOnlyList<DayAdd>? OnADay = null, OnCalendar? Calendar = null,
    PlainWords? Plain = null, bool AboutPeople = false);

/// <param name="Name">"Shopping".</param>
public sealed record Shortcut(string Name, string Path);

/// <summary>Something that can be added on a day from the calendar. Its page is opened with <c>?on=yyyy-MM-dd</c>.</summary>
/// <param name="Title">"A job around the house".</param>
/// <param name="Needs">The permission without which it isn't offered.</param>
public sealed record DayAdd(string Title, string Path, string? Needs = null);

/// <summary>What a part has on the calendar, for "What shows on your calendar". Foyer makes the switch for the whole of it: off, the part isn't asked.</summary>
/// <param name="Says">What that is: "Meals on the plan".</param>
/// <param name="Kinds">Kinds with a switch each, under the part's own.</param>
public sealed record OnCalendar(string Says, IReadOnlyList<DateKind>? Kinds = null);

/// <summary>One kind of date a part has. It's named in <see cref="DatedItem.Kinds"/> by its setting's id.</summary>
/// <param name="Shown">One of the part's own <see cref="ModuleInfo.Settings"/>, each person's alone. What it usually is, is what everyone starts with.</param>
/// <param name="Name">What it's called under the part's name: "Bills".</param>
/// <param name="Choose">A page of the part's own, where a person chooses among them. It leads back to <c>/calendar/shows</c>.</param>
/// <param name="ChooseTitle">What the link there says: "Choose which bills".</param>
public sealed record DateKind(Setting<bool> Shown, string Name, string? Choose = null, string? ChooseTitle = null);

/// <summary>Something a person may do in a part. Its id is a policy, for <c>[Authorize]</c> and <c>RequireAuthorization</c>, and what <see cref="Roles.May"/> is asked.</summary>
/// <param name="Id">The part's id and a name: "mise.plan". Kept with people's choices, so it never changes.</param>
/// <param name="Title">"Change the week's plan".</param>
/// <param name="Assistants">Whether someone's assistants may have it when they do.</param>
/// <param name="Everyone">Whether children have it too until an adult says otherwise. Adults start with it, unless nobody does.</param>
/// <param name="StartsOff">Nobody has it, adults neither, until an adult gives it to them on their page: for what can't be undone.</param>
public sealed record Permission(string Id, string Title, string Description, bool Everyone = false, bool Assistants = true, bool StartsOff = false);

/// <param name="Covers">Other addresses the tab is lit for, besides its own and what's below it.</param>
/// <param name="Badge">Where to fetch a small number for it, under <c>/{id}/_parts/</c>. The page doesn't wait for it.</param>
/// <param name="Needs">The permission without which it isn't shown.</param>
/// <param name="Feature">One of the part's own <see cref="ModuleInfo.Switches"/>, without which it isn't shown. Its pages say so themselves (<see cref="NeedsFeatureAttribute"/>). Never the first tab's.</param>
/// <param name="Plus">For adding something: raised among the others, wherever it stands. The part's own script may open it over the page; without one it's a page.</param>
/// <param name="Under">Its pages, for the side of a wide screen.</param>
/// <param name="GivesWay">Left out on a phone when there are more than five. The last tab then has to have a link to it.</param>
/// <param name="Turning">Pictures it takes in turn, by the clock. <paramref name="Icon"/> stands wherever it doesn't turn.</param>
public sealed record Tab(string Path, string Name, string Icon, IReadOnlyList<string>? Covers = null, string? Badge = null, string? Needs = null, bool Plus = false, bool GivesWay = false, string? Feature = null,
    IReadOnlyList<Under>? Under = null, Turning? Turning = null);

/// <param name="Shapes">What goes inside an icon's svg, 24 by 24. The part's own constants: it's written as it is.</param>
/// <param name="Every">How many minutes each stays, for whoever is looking. Nought, and they don't turn.</param>
public sealed record Turning(IReadOnlyList<string> Shapes, Setting<string> Every)
{
    /// <summary>The picture at <paramref name="now"/>, the same on every screen, or null where they don't turn.</summary>
    public string? Shape(ISettings settings, Whom whom, DateTimeOffset now) =>
        int.Parse(settings.Get(Every, whom), System.Globalization.CultureInfo.InvariantCulture) is var minutes and > 0 ? Shapes[(int)(now.ToUnixTimeSeconds() / 60 / minutes % Shapes.Count)] : null;
}

/// <summary>A page under a tab, listed at the side of a wide screen while that tab is open. The tab's own page has to have a link to it: a phone shows no list.</summary>
/// <param name="Needs">As a tab's.</param>
/// <param name="Feature">As a tab's.</param>
public sealed record Under(string Path, string Name, string? Needs = null, string? Feature = null);

/// <summary>A part's card on Home: a component whose root is a <c>section</c>. Only one that can open the part is shown it.</summary>
public interface IHasCard
{
    Type Card { get; }

    /// <summary>In the wide column on a desktop, rather than the narrow one.</summary>
    bool Wide => false;
}

/// <summary>
/// What a part puts round its own pages, and nobody else's: on every one of them, drawn before the page and by the part's own container. The page is
/// drawn without one that fails or takes more than a second, so keep them quick. Links and words only, no forms. What a person may do and
/// the features that are on are for the component to ask. It's drawn apart from the page: it has no HttpContext parameter and no NavigationManager, and what the
/// accessor gives is a copy of the page's request, which only it reads. A form's fields are in it, and never its files.
/// </summary>
public interface IHasAround
{
    /// <summary>In the top bar beside the way to the other parts: who or what these pages are about. Its links and its own <c>details</c> only.</summary>
    Type? Named => null;

    /// <summary>One row above the page, 44 points high on a phone.</summary>
    Type? Above => null;

    /// <summary>At the side of a wide screen, over the list of the open tab's pages. A phone doesn't show it.</summary>
    Type? Beside => null;
}

/// <summary>Something waiting for a person: a bill, a medicine, a job. It leaves the list when it's done.</summary>
/// <param name="Action">What the link says: "Look", "How".</param>
/// <param name="Occasion">
/// Which time round this is: the day it's due, say. Someone who has cleared it isn't shown it again until this changes, or its title or path does, so give one where
/// <paramref name="Detail"/> changes by itself from day to day, or where the same thing comes round with the same words. Nobody is shown it. Without one the detail counts instead.
/// </param>
/// <param name="About">
/// What it is, as an id and never words, with an <paramref name="Occasion"/>: they then say which it is, instead of the title and path. Give the same two in a <see cref="Notice"/> about it, and it's
/// listed once and cleared once. 120 characters at most.
/// </param>
public sealed record AttentionItem(string Title, string Detail, string Path, string Action = "Look", string? Occasion = null, string? About = null)
{
    /// <summary>
    /// The occasion of something that's worse late: its day, another from the day after, and another before it, for a <see cref="Notice"/> that says it ahead. Cleared ahead it's still there on the day; cleared then, it's
    /// back once when it's late, and stays away after that.
    /// </summary>
    public static string When(DateOnly due, DateOnly today) => due.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + (today > due ? " overdue" : today < due ? " ahead" : "");
}

/// <summary>What a part adds to "Needs a look". Register one; it's asked only for people who can open the part. Any API method it calls goes in an <see cref="RpcAttribute"/> on it, for assistants.</summary>
public interface IAttention
{
    string Module { get; }
    Task<IReadOnlyList<AttentionItem>> GetAsync(ClaimsPrincipal user, CancellationToken ct);
}

/// <summary>Something a part has on a day: a meal, a bill, a job.</summary>
/// <param name="Time">By the household's clock; null when it has none.</param>
/// <param name="Path">Its page, starting with the part's id.</param>
/// <param name="Feature">The feature it's part of: off, it isn't shown.</param>
/// <param name="Until">When it's over that day, for one with a time.</param>
/// <param name="Around">For work about the home.</param>
/// <param name="Kinds">Which of the part's <see cref="OnCalendar.Kinds"/> it is, by their settings' ids. The calendar leaves it out for someone who has any of them off; "Around the house" never does.</param>
public sealed record DatedItem(DateOnly Day, TimeOnly? Time, string Title, string Detail, string Path, string? Feature = null, TimeOnly? Until = null, AroundHome? Around = null, IReadOnlyList<string>? Kinds = null);

/// <summary>Work about the home, which Foyer puts together by day from every part under "Around the house". An open one whose day has gone stays on that day, so it's listed as late.</summary>
/// <param name="PersonId">Whose it is, as <see cref="IPeople"/> has them; null for anyone.</param>
/// <param name="Booked">Somebody is coming that day, rather than it only being due.</param>
/// <param name="GardenWaste">It makes garden waste, or for bins, takes it.</param>
/// <param name="Bins">For bins: each kind once, however many there are.</param>
public sealed record AroundHome(AroundKind Kind, Guid? PersonId = null, bool Booked = false, bool GardenWaste = false, IReadOnlyList<HomeBin>? Bins = null);

/// <summary>A bin as it's drawn: its name is always with it.</summary>
/// <param name="Lid">"#d5224f".</param>
/// <param name="Body">The same; null for the usual.</param>
public sealed record HomeBin(string Name, string Lid, string? Body = null);

public enum AroundKind { Bins = 1, Job = 2, Garden = 3 }

/// <summary>What a part adds to the calendar. Register one; it's asked only for people who can open the part. Any API method it calls goes in an <see cref="RpcAttribute"/> on it, for assistants.</summary>
public interface IDates
{
    string Module { get; }

    /// <summary>The most it's ever asked for at once.</summary>
    const int MostDays = 64;

    /// <summary>What's on from the first day to the last, both included: <see cref="MostDays"/> at most.</summary>
    Task<IReadOnlyList<DatedItem>> GetAsync(DateOnly first, DateOnly last, ClaimsPrincipal user, CancellationToken ct);

    /// <summary>What someone has chosen on the pages of its kinds (<see cref="DateKind.Choose"/>), in a few words by the kind's setting: "2 categories hidden". Only what there is to say.</summary>
    Task<IReadOnlyDictionary<string, string>> ChosenAsync(ClaimsPrincipal user, CancellationToken ct) => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
}

/// <summary>A setting a part keeps itself, since changing it changes what's recorded (<see cref="Takes.Converts"/>).</summary>
/// <param name="Value">What it is now, as the setting would keep it.</param>
/// <param name="Path">The part's own page that changes it.</param>
public sealed record KeptByPart(string Id, string Value, string Path, DateTimeOffset? ChangedAt = null);

/// <summary>What a part says of the settings it keeps itself. Register one if it has any; it's asked for the settings page alone.</summary>
public interface IKeepsSettings
{
    string Module { get; }
    Task<IReadOnlyList<KeptByPart>> GetAsync(ClaimsPrincipal user, CancellationToken ct);
}

public sealed record SearchHit(string Title, string Detail, string Path);

/// <summary>What a part adds to search. Register one; it's asked only for people who can open the part. Any API method it calls goes in an <see cref="RpcAttribute"/> on it, for assistants.</summary>
public interface ISearch
{
    string Module { get; }
    Task<IReadOnlyList<SearchHit>> FindAsync(string words, ClaimsPrincipal user, CancellationToken ct);
}
