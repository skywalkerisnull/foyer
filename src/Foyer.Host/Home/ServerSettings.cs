using Foyer.Host.Infrastructure;

namespace Foyer.Host.Home;

/// <summary>
/// What only whoever runs Foyer sets: how long it waits, how often it looks, how much it takes in and how long it keeps things. Each is read where it's used, each time (ADR-0019).
/// Where one can't sensibly be less than another, it's asked with a method here that sees to it, so that no two of them can be set to stop anything working.
/// </summary>
internal static class ServerSettings
{
    private const string Calendars = "Calendars", Weather = "Weather", Outside = "Services outside Foyer", Models = "AI models", Asks = "Assistants", Kept = "How long things are kept", Sizes = "Sizes", Home = "Foyer itself", Screens = "On phones and computers";

    private static Setting<T> Runs<T>(string group, Setting<T> setting, string measure = "", Takes takes = Takes.Live) =>
        setting with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform, Group = group, Measure = measure, Takes = takes };

    private static Setting<TimeSpan> Wait(string id, string key, string title, string description, int usual, int least = 2, int most = 60) =>
        Runs(Outside, Setting.Duration(id, key, title, description, TimeSpan.FromSeconds(usual), TimeSpan.FromSeconds(least), TimeSpan.FromSeconds(most)));

    private static Setting<int> Answer(string id, string key, string title, string description, int usual, int most = 32) =>
        Runs(Outside, Setting.Size(id, key, title, description, usual << 20, 1 << 20, most << 20));

    // Foyer itself

    public static Setting<string> PartsKept { get; } = Runs(Home, PartSettings.Moments("home.parts_kept", "Home:PartsKept", "How long what's known of the parts is used again",
        "Before the database is asked again which are on, and who may open them. What's taken away from someone can last that much longer.", 1000, 500, 1000, 2000, 3000, 4000, 5000));

    public static Setting<TimeSpan> PartsMakeDo { get; } = Runs(Home, Setting.Duration("home.parts_make_do", "Home:PartsMakeDo", "How long to go on without the database",
        "On what was last known of the parts. After that pages say that Foyer isn't available.", TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(2)));

    /// <summary>For all homes together, in each container.</summary>
    public static Setting<int> MemoryMost { get; } = Runs(Home, Setting.Size("home.memory_most", "Home:MemoryMost", "How much is remembered of homes",
        "So that it needn't be read or worked out again. Over this, what's longest unused is forgotten first, and the next page that needs it takes a little longer.", 128 << 20, 16 << 20, 1 << 30));

    /// <summary>Ten seconds at most, as a change that's tried first can be kept only once every container has it.</summary>
    public static Setting<TimeSpan> SettingsLook { get; } = Runs(Home, Setting.Duration("home.settings_look", "Home:SettingsLook", "How often to look for changed settings",
        "Each container looks by itself.", TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10)), takes: Takes.NextRound);

    /// <summary>Whoever comes back has all of it asked for them before they're answered, so this only costs or saves.</summary>
    public static Setting<TimeSpan> UnusedLook { get; } = Runs(Home, Setting.Duration("home.unused_look", "Home:UnusedLook", "How often to look for changes when nobody's using Foyer",
        "For changed settings, and which parts are on. Each container looks by itself, once nobody has used it for a minute. Whoever opens Foyer next has what was changed at once. Less often costs less where the database is paid for by use.",
        TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1)));

    /// <summary>By when a change is in every page that's shown, however long a container last meant to wait before it looked: one that nobody was using looks before it shows one.</summary>
    public static readonly TimeSpan ShownEverywhere = TimeSpan.FromSeconds(SettingsLook.Most + 3);

    /// <summary>By when every container has heard of a change, however long each last meant to wait before it looked.</summary>
    public static readonly TimeSpan HeardEverywhere = TimeSpan.FromSeconds(Math.Max(SettingsLook.Most, UnusedLook.Most) + 3);

    /// <summary>No finer than usual: what's finer may quote what people wrote, and the log never does. Only the server's files can ask for that.</summary>
    public static Setting<string> LogLevel { get; } = Runs(Home, Setting.Choice("home.log_level", "Home:LogLevel", "How much is written in the log",
        "Of Foyer's own and of the libraries under it, but for those the server's files name: they stay as they are there. The library that answers assistants only ever writes errors, as the rest of what it writes repeats what they sent. Only errors also leaves out warnings worth seeing, such as that people were turned away for coming too fast.",
        "Information", [("Information", "What it does, warnings and errors"), ("Warning", "Warnings and errors"), ("Error", "Only errors")]));

    /// <summary>Entra forgets a refresh token that's gone unused for 90 days.</summary>
    public static Setting<int> SignedInIdle { get; } = Runs(Home, Setting.Number("home.signed_in_idle", "Home:SignedInIdle", "How long someone stays signed in without using Foyer",
        "On each phone or computer. Whoever holds one that's unlocked can use Foyer as them for as long. The sign-in provider is still asked about every hour, so someone it has shut out is out by then. At 0 they sign in again whenever its sign-in runs out, often after an hour. A change counts within the hour.", 30, 0, 90), "days");
    public static Setting<int> SignedInMost { get; } = Runs(Home, Setting.Number("home.signed_in_most", "Home:SignedInMost", "How long someone stays signed in at most",
        "However often they use Foyer, they sign in again after this long. A change counts within the hour.", 180, 1, 365), "days");

    // Calendars

    public static Setting<TimeSpan> CalendarRefresh { get; } = Runs(Calendars, Setting.Duration("home.calendar_refresh", "Home:CalendarRefresh", "Microsoft 365 and Google: how often calendars are read",
        "Each person's.", TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(5), TimeSpan.FromHours(2)), takes: Takes.NextRound);

    private static Setting<TimeSpan> CalendarLate { get; } = Runs(Calendars, Setting.Duration("home.calendar_late", "Home:CalendarLate", "Microsoft 365 and Google: when a calendar is said to be behind",
        "Once it hasn't been read for this long. Never less than twice how often they're read, and ten minutes.", TimeSpan.FromMinutes(40), TimeSpan.FromMinutes(20), TimeSpan.FromDays(1)));

    public static Setting<TimeSpan> WebCalendarRefresh { get; } = Runs(Calendars, Setting.Duration("home.web_calendar_refresh", "Home:WebCalendarRefresh", "From the web: how often calendars are read",
        "Whoever has the calendar may mind being asked too often.", TimeSpan.FromHours(1), TimeSpan.FromMinutes(15), TimeSpan.FromDays(1)), takes: Takes.NextRound);

    private static Setting<TimeSpan> WebCalendarLate { get; } = Runs(Calendars, Setting.Duration("home.web_calendar_late", "Home:WebCalendarLate", "From the web: when a calendar is said to be behind",
        "Once it hasn't been read for this long. Never less than twice how often they're read, and ten minutes.", TimeSpan.FromHours(3.5), TimeSpan.FromMinutes(40), TimeSpan.FromDays(3)));

    public static Setting<TimeSpan> CalendarWait { get; } = Runs(Calendars, Setting.Duration("home.calendar_wait", "Home:CalendarWait", "How long a page waits for a calendar",
        "When someone has just connected one, or changed what it shares. After that it's read in the background.", TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10)));

    public static Setting<int> WebCalendarsEach { get; } = Runs(Calendars, Setting.Number("home.web_calendars_each", "Home:WebCalendarsEach", "From the web: calendars a person may add",
        "Those there already stay.", 10, 1, 30), "calendars");

    public static Setting<int> WebCalendarSize { get; } = Runs(Calendars, Setting.Size("home.web_calendar_size", "Home:WebCalendarSize", "From the web: largest calendar",
        "One that's bigger isn't read, and its owner is told.", 5 << 20, 1 << 20, 20 << 20));

    public static Setting<int> WebCalendarEvents { get; } = Runs(Calendars, Setting.Number("home.web_calendar_events", "Home:WebCalendarEvents", "From the web: most events in a calendar",
        "In the four and a half months that are read. One with more isn't read, and its owner is told.", 4200, 500, 10_000), "events");

    public static TimeSpan LateOf(ISettings settings) => PartSettings.Longer(settings.Get(CalendarLate), 2 * settings.Get(CalendarRefresh) + TimeSpan.FromMinutes(10));
    public static TimeSpan WebLateOf(ISettings settings) => PartSettings.Longer(settings.Get(WebCalendarLate), 2 * settings.Get(WebCalendarRefresh) + TimeSpan.FromMinutes(10));

    // Weather

    public static Setting<TimeSpan> WeatherRefresh { get; } = Runs(Weather, Setting.Duration("home.weather_refresh", "Home:WeatherRefresh", "How often the weather is fetched",
        "From Open-Meteo, up to ten minutes later so that not every home asks at once. It's free, and asks not to be asked often.", TimeSpan.FromHours(4), TimeSpan.FromHours(1), TimeSpan.FromHours(5)), takes: Takes.NextRound);

    public static Setting<TimeSpan> HouseWeatherRefresh { get; } = Runs(Weather, Setting.Duration("home.house_weather_refresh", "Home:HouseWeatherRefresh", "How often the weather is fetched from Home Assistant",
        "What its sensors say is of use by the hour.", TimeSpan.FromHours(1), TimeSpan.FromMinutes(15), TimeSpan.FromHours(5)), takes: Takes.NextRound);

    /// <summary>No less than usual: the garden adds up a box's water from when it was last filled.</summary>
    public static Setting<int> WeatherKept { get; } = Runs(Weather, Setting.Number("home.weather_kept", "Home:WeatherKept", "How long each hour's weather is kept",
        "The garden works out each box's water from it. What's older is deleted when the weather's next fetched, so making this shorter again can't be undone. Each day's own weather is kept for good.", 40, 40, 400), "days", Takes.NextRound);

    // Services outside Foyer

    public static Setting<TimeSpan> HouseWait { get; } = Wait("home.house_wait", "Home:HouseWait", "Home Assistant: how long to wait", "For each answer.", 8);
    public static Setting<int> HouseSize { get; } = Answer("home.house_size", "Home:HouseSize", "Home Assistant: largest answer", "But for its lists of everything there is.", 1);
    public static Setting<int> HouseListSize { get; } = Answer("home.house_list_size", "Home:HouseListSize", "Home Assistant: longest list", "Of everything there is, or of what its sensors have said. A house with many devices has a long one.", 16);
    public static Setting<TimeSpan> WebCalendarWait { get; } = Wait("home.web_calendar_wait", "Home:WebCalendarWait", "Calendars from the web: how long to wait", "For each calendar.", 15);
    public static Setting<TimeSpan> WeatherWait { get; } = Wait("home.weather_wait", "Home:WeatherWait", "Weather: how long to wait", "For each answer of Open-Meteo's.", 10);
    public static Setting<int> WeatherSize { get; } = Answer("home.weather_size", "Home:WeatherSize", "Weather: largest answer", "Of Open-Meteo's.", 1, 8);
    public static Setting<TimeSpan> MicrosoftWait { get; } = Wait("home.microsoft_wait", "Home:MicrosoftWait", "Microsoft 365 and Google: how long to wait", "For each answer.", 15);
    public static Setting<int> MicrosoftSize { get; } = Answer("home.microsoft_size", "Home:MicrosoftSize", "Microsoft 365 and Google: largest answer", "A calendar comes in pages, each an answer.", 8);
    public static Setting<TimeSpan> PushWait { get; } = Wait("home.push_wait", "Home:PushWait", "Notifications: how long to wait", "For a phone maker's push service to take one.", 15);

    public static Setting<TimeSpan> FilesWait { get; } = Wait("home.files_wait", "Home:FilesWait", "Files such as photos: how long to wait", "For where they're kept to take one, or to begin to give one.", 20, 5, 120);

    // AI models. Their keys are under Lumen's, so they're only shown where there's a gateway.

    public static Setting<TimeSpan> ModelQuiet { get; } = Runs(Models, Setting.Duration("home.lumen_quiet", "Lumen:Quiet", "How long a model may say nothing",
        "Then it's given up on. One that thinks first may be a while.", TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5)));
    public static Setting<TimeSpan> LumenAnswer { get; } = Runs(Models, Setting.Duration("home.lumen_answer", "Lumen:Answer", "Lumen: longest an answer may take", "With everything it looks up on the way.",
        TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(150), TimeSpan.FromMinutes(10)));
    public static Setting<TimeSpan> ModelAnswer { get; } = Runs(Models, Setting.Duration("home.model_answer", "Lumen:ModelAnswer", "AI models: longest a part waits for an answer", "For a whole answer.",
        TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(90), TimeSpan.FromMinutes(6)));
    public static Setting<TimeSpan> ModelsListed { get; } = Runs(Models, Setting.Duration("home.models_listed", "Lumen:ModelsListed", "How long the gateway's list of models is used again", "Before it's asked again which it has.",
        TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)));
    public static Setting<TimeSpan> NamesWait { get; } = Runs(Models, Setting.Duration("home.lumen_names_wait", "Lumen:NamesWait", "Lumen: how long to wait for the names to hide", "Each part says which. Without them nothing is sent.",
        TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20)));
    public static Setting<int> ModelLetters { get; } = Runs(Models, Setting.Number("home.model_letters", "Lumen:ModelLetters", "AI models: longest question a part may ask", "In letters, with what it says about how to answer.", 100_000, 50_000, 200_000), "letters");
    public static Setting<int> ModelTokens { get; } = Runs(Models, Setting.Number("home.model_tokens", "Lumen:ModelTokens", "AI models: longest answer a part may have", "In tokens, about four letters each.", 16_000, 8000, 32_000), "tokens");
    public static Setting<int> LumenHistory { get; } = Runs(Models, Setting.Number("home.lumen_history", "Lumen:History", "Lumen: messages sent again", "How far back in a conversation it can see. More costs more.", 20, 10, 40), "messages");
    public static Setting<int> LumenHistoryLetters { get; } = Runs(Models, Setting.Number("home.lumen_history_letters", "Lumen:HistoryLetters", "Lumen: most of a conversation sent again", "In letters. The oldest is left out first.", 30_000, 15_000, 60_000), "letters");
    public static Setting<int> LumenFound { get; } = Runs(Models, Setting.Number("home.lumen_found", "Lumen:Found", "Lumen: most it reads of one thing it looked up", "In letters.", 24_000, 12_000, 48_000), "letters");
    public static Setting<int> LumenTools { get; } = Runs(Models, Setting.Number("home.lumen_tools", "Lumen:Tools", "Lumen: most ways to look things up", "Offered to a model at once. Some can't take many.", 100, 50, 200), "ways");
    public static Setting<int> LumenAtOnce { get; } = Runs(Models, Setting.Number("home.lumen_at_once", "Lumen:AtOnce", "Lumen: things looked up at once", "Each time it looks things up.", 8, 4, 16), "things");
    public static Setting<int> LumenDrafts { get; } = Runs(Models, Setting.Number("home.lumen_drafts", "Lumen:Drafts", "Lumen: suggestions in one answer", "Each waits for someone to press it.", 10, 5, 20), "suggestions");
    public static Setting<int> LumenQuestion { get; } = Runs(Models, Setting.Number("home.lumen_question", "Lumen:Question", "Lumen: longest question", "In letters.", 2000, 1000, 4000), "letters");

    // Assistants

    public static Setting<TimeSpan> AskLasts { get; } = Runs(Asks, Setting.Duration("home.ask_lasts", "Home:AskLasts", "How long an assistant's question waits", "After that it has to ask again.",
        TimeSpan.FromHours(1), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2)));
    public static Setting<TimeSpan> YesLasts { get; } = Runs(Asks, Setting.Duration("home.yes_lasts", "Home:YesLasts", "A yes to an assistant's change holds for", "The assistant has to come back for it within this.",
        TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(30)));
    public static Setting<int> AsksWaiting { get; } = Runs(Asks, Setting.Number("home.asks_waiting", "Home:AsksWaiting", "Questions one assistant may have waiting", "From one assistant, for one person. Then it can't ask more.", 10, 5, 20), "questions");
    public static Setting<int> NoesUntilPause { get; } = Runs(Asks, Setting.Number("home.noes_until_pause", "Home:NoesUntilPause", "How many noes until an assistant has to stop asking", "Within how long it then has to wait.", 3, 2, 6), "times");
    public static Setting<TimeSpan> NoLasts { get; } = Runs(Asks, Setting.Duration("home.no_lasts", "Home:NoLasts", "How long an assistant has to wait after a no", "To ask for the same again, or for anything after several.",
        TimeSpan.FromHours(1), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2)));
    public static Setting<TimeSpan> BetweenAsks { get; } = Runs(Asks, Setting.Duration("home.between_asks", "Home:BetweenAsks", "At least this long between notifications that an assistant is asking", "What it asks in between is on the Assistants page.",
        TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(150), TimeSpan.FromMinutes(10)));

    // On phones and computers. Each page says those that have been changed (App.razor), and the service worker's is written into it.

    private static Setting<TimeSpan> Script(string id, string key, string title, string description, int usual, int least, int most) =>
        Runs(Screens, Setting.Duration(id, key, title, description, TimeSpan.FromSeconds(usual), TimeSpan.FromSeconds(least), TimeSpan.FromSeconds(most)));

    private static readonly IReadOnlyList<(string Name, Setting<TimeSpan> Setting)> InScripts =
    [
        ("ahead", Script("home.fetch_ahead", "Home:FetchAhead", "How long a page is left alone before others are fetched ahead", "So that the next one is there at once.", 2, 1, 10)),
        ("fresh", Script("home.fetched_fresh", "Home:FetchedFresh", "How long a page fetched ahead is good for", "After that it's fetched again when it's opened.", 30, 10, 120)),
        ("look", Script("home.new_build_look", "Home:NewBuildLook", "How often an open page looks for a new version", "It's then loaded again once it's left alone.", 300, 60, 3600)),
        ("form", Script("home.offline_form", "Home:OfflineForm", "How long a form waits before it's kept for later", "Then it's sent once Foyer answers again.", 8, 4, 16)),
        ("send", Script("home.offline_send", "Home:OfflineSend", "How long to wait when what was done offline is sent", "For each thing.", 20, 10, 40)),
        ("again", Script("home.offline_again", "Home:OfflineAgain", "How often to try to reach Foyer again", "While a page is open and it isn't answering.", 15, 8, 30)),
        ("save", Script("home.offline_save", "Home:OfflineSave", "How often pages are saved for offline", "At most, while Foyer is being used.", 300, 150, 600)),
    ];

    /// <summary>How long a page is waited for when there's a saved copy of it.</summary>
    public static Setting<TimeSpan> SavedPageAfter { get; } = Script("home.saved_page_after", "Home:SavedPageAfter", "How long until a saved page is shown instead",
        "When Foyer is slow to answer and the page has been saved. Each phone takes it up as it next looks for a new version.", 5, 2, 15);

    /// <summary>What scripts are told, in thousandths of a second: only what isn't as usual, which they know. Null for none.</summary>
    public static string? ForScripts(ISettings settings) =>
        InScripts.Where(s => settings.Get(s.Setting) != s.Setting.Of(s.Setting.Usual)).ToDictionary(s => s.Name, s => (int)settings.Get(s.Setting).TotalMilliseconds) is { Count: > 0 } changed ? System.Text.Json.JsonSerializer.Serialize(changed) : null;

    // Sizes

    /// <summary>More than any request may be (30 MB), or those just over would be hung up on.</summary>
    public static Setting<int> FormTooBig { get; } = Runs(Sizes, Setting.Size("home.form_too_big", "Home:FormTooBig", "How much of a form that's too big is read",
        "Nothing of it is kept. Read to its end, whoever sent it is told that it's too big; past this the server hangs up.", 200 << 20, 30 << 20, 500 << 20));
    public static Setting<int> SearchLongest { get; } = Runs(Sizes, Setting.Number("home.search_longest", "Home:SearchLongest", "Longest search", "In letters.", 100, 20, 200), "letters");
    public static Setting<int> DevicesEach { get; } = Runs(Sizes, Setting.Number("home.devices_each", "Home:DevicesEach", "Devices a person may have notifications on", "Those there already stay.", 20, 1, 50), "devices");

    // How long things are kept

    public static Setting<TimeSpan> PushLife { get; } = Runs(Kept, Setting.Duration("home.push_life", "Home:PushLife", "How long a notification waits for a phone",
        "One that's off or out of reach. Those that are of no use sooner say so themselves.", TimeSpan.FromHours(1), TimeSpan.FromMinutes(5), TimeSpan.FromDays(1)));

    /// <summary>More than a week, which is the longest anything is listed and as early as anyone may ask to be told.</summary>
    public static Setting<int> SentKept { get; } = Runs(Kept, Setting.Number("home.notices_sent_kept", "Home:NoticesSentKept", "How long it's remembered which notifications were sent",
        "So that nobody is told the same thing twice.", 30, 8, 90), "days", Takes.NextRound);
    /// <summary>At least a few days, as a backup is brought back that old.</summary>
    public static Setting<int> FilesKept { get; } = Runs(Kept, Setting.Number("home.files_kept", "Home:FilesKept", "How long a removed photo's file is kept",
        "Nobody can see it. It's for bringing back a backup from before it was removed, so no shorter than your oldest backup. Files that nothing names go after as long. Made shorter, those older go within hours, and that can't be undone.", 30, 3, 365), "days", Takes.NextRound);
    public static Setting<TimeSpan> HeardBack { get; } = Runs(Kept, Setting.Duration("home.heard_back", "Home:HeardBack", "How long a part is told again what someone did",
        "With one of its notifications, when it can't take it. Then it's never told: made shorter, what has waited longer than that is dropped within minutes, and that can't be undone.", TimeSpan.FromDays(1), TimeSpan.FromHours(1), TimeSpan.FromDays(3)), takes: Takes.NextRound);
    public static Setting<int> SentChangesKept { get; } = Runs(Kept, Setting.Number("home.sent_changes_kept", "Home:SentChangesKept", "How long it's remembered what phones sent",
        "What's done offline goes later, and is done once however often it's sent. A phone that's away for longer could do it twice.", 60, 60, 365), "days");

    /// <summary>No less than usual, so that nobody loses what they could see.</summary>
    public static Setting<int> ActsKept { get; } = Runs(Kept, Setting.Number("home.assistant_acts_kept", "Home:AssistantActsKept", "How long what assistants did is kept",
        "What's older is deleted within the hour, so making this shorter again can't be undone. How much Lumen and the parts asked of models goes with it.", 90, 90, 730), "days", Takes.NextRound);

    public static IReadOnlyList<Setting> All { get; } =
    [
        .. PartSettings.All, .. HomeLimits.All, PartsKept, PartsMakeDo, MemoryMost, SettingsLook, UnusedLook, LogLevel, SignedInIdle, SignedInMost,
        CalendarRefresh, CalendarLate, WebCalendarRefresh, WebCalendarLate, CalendarWait, WebCalendarsEach, WebCalendarSize, WebCalendarEvents,
        WeatherRefresh, HouseWeatherRefresh, WeatherKept,
        HouseWait, HouseSize, HouseListSize, WebCalendarWait, WeatherWait, WeatherSize, MicrosoftWait, MicrosoftSize, PushWait, FilesWait,
        ModelQuiet, LumenAnswer, ModelAnswer, ModelsListed, NamesWait, ModelLetters, ModelTokens, LumenHistory, LumenHistoryLetters, LumenFound, LumenTools, LumenAtOnce, LumenDrafts, LumenQuestion,
        AskLasts, YesLasts, AsksWaiting, NoesUntilPause, NoLasts, BetweenAsks,
        .. InScripts.Select(s => s.Setting), SavedPageAfter,
        FormTooBig, SearchLongest, DevicesEach,
        PushLife, SentKept, FilesKept, HeardBack, SentChangesKept, ActsKept,
    ];
}
