using System.Collections.Concurrent;
using System.Collections.Frozen;
using Foyer.Host.Parts;
using F = Foyer.Host.Home.From;

namespace Foyer.Host.Home;

/// <summary>One row of <c>home.setting_values</c>: what one level says, for the home, a subject or a person.</summary>
/// <param name="SaidOn">What <see cref="OldPlaces"/> had to say of a notification nobody chose on or off for.</param>
internal sealed record KeptSetting(string Setting, From At, Guid? Person, string Subject, Said Says, bool? SaidOn = null)
{
    public (string, From, Guid?, string) Key => (Setting, At, Person, Subject);
}

/// <summary>Up to which change something was read: a home's version and the installation's, and which tables each counts in (<see cref="Data.SettingsVersionEntity"/>).</summary>
internal readonly record struct SettingsMark(long Home, Guid Began, long Servers = 0, Guid ServersBegan = default);

/// <summary>Everything chosen, as it was at one moment, and what has been worked out from it since. A change makes another.</summary>
/// <param name="people">Who signs in by which subject.</param>
internal sealed class KeptSettings(IEnumerable<KeptSetting> rows, IReadOnlyDictionary<string, Guid> people, SettingsMark mark = default)
{
    private readonly FrozenDictionary<(string, From, Guid?, string), KeptSetting> rows = rows.ToFrozenDictionary(r => r.Key);

    public static KeptSettings Nothing { get; } = new([], new Dictionary<string, Guid>());

    public SettingsMark Mark { get; } = mark;

    /// <summary>Whether what's there now is this and what changed since. Not when nothing was read yet, tables were made again, or a kept copy was put back: then all of it is read.</summary>
    public bool GoesOnTo(SettingsMark now) => this != Nothing && (now.Began, now.ServersBegan) == (Mark.Began, Mark.ServersBegan) && now.Home >= Mark.Home && now.Servers >= Mark.Servers;
    public IReadOnlyDictionary<string, Guid> People { get; } = people;
    public IEnumerable<KeptSetting> Rows => rows.Values;

    /// <summary>Only for whom something is kept, so asking about others fills nothing up.</summary>
    public ConcurrentDictionary<(string, Guid?, string), Worked> Answers { get; } = new();

    public KeptSetting? Row(string setting, From at, Guid? person = null, string subject = "") => rows.GetValueOrDefault((setting, at, person, subject));
    public Said? Says(string setting, From at, Guid? person = null, string subject = "") => Row(setting, at, person, subject)?.Says;

    /// <summary>With what has changed since put in its place.</summary>
    public KeptSettings With(IReadOnlyCollection<KeptSetting> changed, IReadOnlyDictionary<string, Guid> people, SettingsMark mark)
    {
        var all = rows.ToDictionary(r => r.Key, r => r.Value);
        foreach (var row in changed) all[row.Key] = row;
        return new(all.Values, people, mark);
    }
}

/// <summary>What one home has chosen and agreed to, as it was last read, and how far that was. Each home's is in <see cref="HomeMemory"/>, and is read again when it has been forgotten.</summary>
internal sealed class HomesSettings
{
    private volatile KeptSettings kept = KeptSettings.Nothing;
    private volatile IReadOnlyDictionary<string, string> models = new Dictionary<string, string>();

    /// <summary>Held while it's read: of two that find it gone one reads it.</summary>
    public SemaphoreSlim Turn { get; } = new(1, 1);

    public KeptSettings Kept { get => kept; set => (Begun, kept) = (Begun ?? value, value); }

    /// <summary>As it was first read, for what takes effect when Foyer starts.</summary>
    public KeptSettings? Begun { get; private set; }

    /// <summary>Which model, and what's agreed to (<see cref="Foyer.Host.Models.ModelChoices"/>).</summary>
    public IReadOnlyDictionary<string, string> Models { get => models; set => models = value; }

    /// <summary>What marks who signs in, the models and the old places as they were then, and whether a trial was over.</summary>
    public string People { get; set; } = "";
    public string Choices { get; set; } = "";
    public string Olds { get; set; } = "";
    public bool Lapsed { get; set; }

    /// <summary>When somebody last went to look, whether or not there was anything new.</summary>
    public long LookedAt { get; set; }
}

/// <summary>What's in force, from memory (ADR-0019). <see cref="HouseholdSettings"/> keeps it up to date; until it first has, what the server's files say holds, and then what's usual. What's Foyer's own is the same
/// for every home and always here; the rest is each home's.</summary>
internal sealed class SettingsReader : ISettings
{
    private readonly FrozenDictionary<string, Setting> declared;
    private readonly FrozenDictionary<string, Said> files;
    private const string What = "home.settings";
    private readonly HomeMemory memory;
    private readonly Lock taking = new();
    private volatile KeptSettings servers = KeptSettings.Nothing;
    private KeptSettings? begun;

    /// <summary>Reads a home's that isn't here, while whoever asks waits. Null until Foyer has begun: before that, what the files say holds. A home a request comes for is read before this is ever needed.</summary>
    public Action<HomesSettings>? Missing { get; set; }

    /// <summary>Whether Foyer was started without what's chosen on its pages (<see cref="IgnoreKey"/>).</summary>
    public bool Ignoring { get; }

    /// <summary>Says to start on what's built in and the server's files alone, when something that was chosen keeps Foyer from working. Nothing is deleted.</summary>
    public const string IgnoreKey = "Foyer:Settings:Ignore";

    /// <summary>Whether the files say so, by any of the usual words for yes; null when it's neither that nor no.</summary>
    public static bool? Ignores(string? said) => said?.Trim().ToLowerInvariant() switch { null or "" or "false" or "0" or "no" or "off" => false, "true" or "1" or "yes" or "on" => true, _ => null };

    /// <param name="files">What this container's own files say of the settings that are its parts', by id. Others' are in the table, as the containers that have them said.</param>
    public SettingsReader(ModuleSet modules, IReadOnlyDictionary<string, Said>? files = null, bool ignoring = false, HomeMemory? memory = null)
    {
        this.memory = memory ?? new(TimeProvider.System, () => long.MaxValue, () => TimeSpan.MaxValue);
        Ignoring = ignoring;
        declared = modules.Settings.ToFrozenDictionary(s => s.Setting.Id, s => s.Setting, StringComparer.Ordinal);
        this.files = (files ?? new Dictionary<string, Said>()).ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>This home's, whether or not it has been read.</summary>
    public HomesSettings Mine => memory.Of(What, () => new HomesSettings());

    /// <summary>This home's, read if it wasn't.</summary>
    public HomesSettings Known
    {
        get
        {
            var mine = Mine;
            if (mine.Kept == KeptSettings.Nothing) Missing?.Invoke(mine);
            return mine;
        }
    }

    /// <summary>This home's. Where there's no home it's what is Foyer's own.</summary>
    public KeptSettings Kept => CurrentHome.IdOrNone is null ? servers : Known.Kept;

    public void TakeUp(KeptSettings now) => TakeUp(CurrentHome.IdOrNone is null ? null : Mine, now);

    public void TakeUp(HomesSettings? mine, KeptSettings now)
    {
        lock (taking)
        {
            // Every home reads Foyer's own along with its own. One that read before a change may only now get here.
            if (servers == KeptSettings.Nothing || servers.Mark.ServersBegan != now.Mark.ServersBegan || now.Mark.Servers >= servers.Mark.Servers)
            {
                servers = new(now.Rows.Where(r => r.At < F.Household), new Dictionary<string, Guid>(), now.Mark);
                begun ??= servers;
            }
        }

        if (mine is null) return;
        mine.Kept = now;
        // What's worked out from them is about as much again.
        memory.Weighs(What, mine, 1_000L * (1 + now.Rows.Count()));
    }

    public T Get<T>(Setting<T> setting, Whom whom = default) => setting.Of(Work(setting, whom).Value);

    public Worked Work(Setting setting, Whom whom)
    {
        var from = InUse(Declared(setting.Id), whom);
        Guid? person = whom.SignIn is { } signIn && from.People.TryGetValue(signIn, out var id) ? id : null;
        return whom.Device is { } device && declared[setting.Id].Cookie is { } cookie && device.Cookies.TryGetValue(cookie, out var said)
            ? Work(from, declared[setting.Id], person, "", said, false)
            : Work(from, declared[setting.Id], person, whom.Subject ?? "", null, whom.IsPlatform);
    }

    /// <summary>The home's as it would be if Foyer started now, or what it would be without the home's choice.</summary>
    public Worked WorkNext(Setting setting, bool withoutHome = false) => Work(Of(Declared(setting.Id), default), declared[setting.Id], null, "", null, withoutHome);

    /// <summary>What's in force for the home or a subject, and what would be if this were chosen for it.</summary>
    /// <param name="value">Null for putting it back.</param>
    public (string Now, string Then) Change(Setting setting, string? value, string? subject)
    {
        var (now, at, whose) = (Of(Declared(setting.Id), default), subject is null ? F.Household : F.Subject, subject ?? "");
        var row = new KeptSetting(setting.Id, at, null, whose, (now.Says(setting.Id, at, null, whose) ?? new()) with { Value = value });
        return (Work(now, Declared(setting.Id), null, whose, null, false).Value, Work(now.With([row], now.People, now.Mark), Declared(setting.Id), null, whose, null, false).Value);
    }

    /// <summary>For someone who isn't here, by who they are.</summary>
    public Worked Work(Setting setting, Guid person) => Work(InUse(Declared(setting.Id), default), declared[setting.Id], person, "", null, false);

    public T Get<T>(Setting<T> setting, Guid person) => setting.Of(Work(setting, person).Value);

    public Setting? Find(string id) => declared.GetValueOrDefault(id);

    /// <summary>What the server's files say: this container's own, or what the one that has the part last wrote down. Null when that hasn't started with this version.</summary>
    public Said? Files(string id, KeptSettings? of = null) => files.GetValueOrDefault(id) ?? (of ?? servers).Says(id, F.Files);

    private KeptSettings InUse(Setting setting, Whom whom) => Of(setting, whom, setting.Takes == Takes.Restart);

    /// <summary>What's kept for the home it's asked for, or for Foyer itself. It fails where it's a home's and nobody has said which.</summary>
    /// <param name="first">As it was when Foyer started.</param>
    private KeptSettings Of(Setting setting, Whom whom, bool first = false)
    {
        if (whom.HomeOf(setting) is not { } home) return first ? begun ?? servers : servers;
        using var _ = CurrentHome.IdOrNone == home ? null : CurrentHome.Be(home);
        var known = Known;
        return first ? known.Begun ?? known.Kept : known.Kept;
    }

    private Setting Declared(string id) => declared.GetValueOrDefault(id) ?? throw new ArgumentException($"There's no setting called '{id}'.", nameof(id));

    private Worked Work(KeptSettings from, Setting setting, Guid? person, string subject, string? device, bool platform)
    {
        var said = new Dictionary<From, Said>();
        void Add(From at, Said? says)
        {
            // What was turned off stays off all the same: starting without the rest may never turn on what somebody didn't want. What people chose for themselves is only theirs, and holds.
            if (Ignoring && !setting.HoldsAlways && at is (F.Platform or F.Household or F.Subject)) says = SettingRules.OnlyOff(setting, says);
            if (says is not null) said[at] = says;
        }

        if (platform)
        {
            Add(F.Files, Files(setting.Id, from));
            Add(F.Platform, from.Says(setting.Id, F.Platform));
            return SettingRules.Work(setting, said, Followed());
        }

        var (own, its) = (person is null ? null : from.Says(setting.Id, F.Person, person), subject.Length == 0 ? null : from.Says(setting.Id, F.Subject, null, subject));
        if (setting.Follows is null)
        {
            // Someone nothing is kept for has the home's answer.
            if (own is null) person = null;
            if (its is null) subject = "";
        }

        // One that follows another depends on what's kept of that too, so it's worked out each time.
        // And nothing is kept with "nothing", which every reader in the process begins with.
        var keep = device is null && setting.Follows is null && from != KeptSettings.Nothing;
        if (keep && from.Answers.TryGetValue((setting.Id, person, subject), out var before)) return before;

        Add(F.Files, Files(setting.Id, from));
        Add(F.Platform, from.Says(setting.Id, F.Platform));
        Add(F.Household, from.Says(setting.Id, F.Household));
        Add(F.Subject, its);
        Add(F.Person, own);
        if (device is not null) Add(F.Device, new(device));
        var answer = SettingRules.Work(setting, said, Followed());
        if (keep) from.Answers[(setting.Id, person, subject)] = answer;
        return answer;

        // ModuleSet has seen that it's there, is the same kind, and doesn't lead back here.
        string? Followed() => setting.Follows is { } other ? Work(from, declared[other], person, subject, null, platform).Value : null;
    }
}
