using System.Security.Claims;
using Foyer.Host.Parts;

namespace Foyer.Host.Home;

/// <summary>Where a value came from, the most general first. Kept in <c>home.setting_values</c> as a number, so none ever changes its own.</summary>
public enum From : short { Usual = 0, Followed = 1, Files = 2, Platform = 3, Household = 4, Subject = 5, Person = 6, Device = 7 }

/// <summary>What one level says of a setting: a value, tighter bounds for itself and those below, or that it's settled here.</summary>
internal sealed record Said(string? Value = null, int? Least = null, int? Most = null, IReadOnlyList<string>? Choices = null, bool Locked = false)
{
    public bool IsNothing => Value is null && Least is null && Most is null && Choices is null && !Locked;

    // Two lists of the same choices are the same word.
    public bool Equals(Said? other) => other is not null && (Value, Least, Most, Locked) == (other.Value, other.Least, other.Most, other.Locked)
        && (Choices is null ? other.Choices is null : other.Choices is not null && Choices.SequenceEqual(other.Choices, StringComparer.Ordinal));

    public override int GetHashCode() => HashCode.Combine(Value, Least, Most, Locked, Choices?.Count);
}

/// <summary>What may be chosen: from the least to the most, or among these.</summary>
/// <param name="By">The last level that made it less than the setting itself allows, if any did.</param>
internal sealed record Bounds(int Least, int Most, IReadOnlyList<string>? Choices, From? By = null)
{
    public static Bounds Of(Setting setting) => new(setting.Least, setting.Most, setting.Choices?.Select(c => c.Value).ToList());

    /// <summary>Tighter by what a level says. What of it reaches outside is cut, and one that leaves nothing is passed over.</summary>
    public Bounds Narrowed(Setting setting, Said said, From by)
    {
        var tighter = setting.IsFigure ? this with { Least = Math.Max(Least, said.Least ?? Least), Most = Math.Min(Most, said.Most ?? Most) }
            : setting.Kind is SettingKind.Choice or SettingKind.Weekday && said.Choices is not null ? this with { Choices = [.. Choices!.Intersect(said.Choices, StringComparer.Ordinal)] }
            : this;
        if (tighter.Least > tighter.Most || tighter.Choices is { Count: 0 }) return this;
        return (tighter.Least, tighter.Most, tighter.Choices?.Count) == (Least, Most, Choices?.Count) ? this : tighter with { By = by };
    }

    /// <summary>The value itself, the nearest that's allowed, or null when there's no such thing.</summary>
    public string? Fit(Setting setting, string kept) =>
        setting.IsFigure ? setting.Nearest(kept, Least, Most) : setting.Kind is SettingKind.Choice or SettingKind.Weekday ? Choices!.Contains(kept, StringComparer.Ordinal) ? kept : null : kept;
}

/// <param name="Value">What's in force.</param>
/// <param name="Of">Where it came from.</param>
/// <param name="Bounds">What could be chosen there now.</param>
/// <param name="Locked">The level that settled it, when one did.</param>
/// <param name="Asked">What was chosen lowest down, when it isn't quite what's in force: "You chose 50. The most allowed here is 30."</param>
internal sealed record Worked(string Value, From Of, Bounds Bounds, From? Locked = null, string? Asked = null);

/// <summary>Who wants to change a setting, by what matters to whether they may.</summary>
/// <param name="Id">Themselves, so that what's their own is known.</param>
/// <param name="Runs">Named in <c>Foyer:RunBy</c>.</param>
/// <param name="May">The permissions they have, in every part.</param>
internal sealed record Asker(Standing Standing, bool Runs, bool IsAssistant, IReadOnlySet<string> May, Guid? Id = null)
{
    /// <summary>Whoever is asking. What they may do in each part is asked of the parts: a request to Foyer's own API is in none, so nothing on it says.</summary>
    public static async Task<Asker> OfAsync(ClaimsPrincipal user, Guid? id, IConfiguration configuration, PartsStore parts, CancellationToken ct) =>
        new(user.IsAdult() ? Standing.Adult : user.IsMember() ? Standing.Child : Standing.Guest, ServersOwn.Names(configuration, RunsFoyer.Key, user), user.IsAssistant(), await parts.PermissionsAsync(user, ct), id);
}

internal enum Standing { Adult, Child, Guest }

/// <summary>How a setting's value is worked out, and who may set it (ADR-0019). Nothing here reads anything: what each level says is handed in.</summary>
internal static class SettingRules
{
    /// <summary>Whether a level's word counts. The server's files always do, and whoever runs Foyer may cap or lock anything.</summary>
    private static bool Counts(Setting setting, From from) => from switch
    {
        From.Files or From.Platform => true,
        From.Household => setting.Lowest >= SettingLevel.Household,
        From.Subject => setting.Lowest == SettingLevel.Subject,
        From.Person => setting.Lowest is SettingLevel.Person or SettingLevel.Device && setting.Highest <= SettingLevel.Person,
        From.Device => setting.Lowest == SettingLevel.Device,
        _ => false,
    };

    /// <summary>Whether a value may be set there. A cap or a lock may be, wherever the level counts.</summary>
    public static bool Holds(Setting setting, From from) => Counts(setting, from) && from switch
    {
        From.Files => true,
        From.Platform => setting.Highest == SettingLevel.Platform,
        From.Household => setting.Highest <= SettingLevel.Household,
        From.Subject => setting.Highest <= SettingLevel.Subject,
        From.Person => setting.Highest <= SettingLevel.Person,
        _ => true,
    };

    /// <summary>What isn't whoever runs Foyer's to choose may still be fixed by them, and then they say at what.</summary>
    private static bool FixedAt(From from, Said level) => from == From.Platform && level.Locked;

    public static bool IsOff(Setting setting, string? value) => setting.Kind == SettingKind.Flag ? value == "false" : setting.NoneIsOff && value is not null && setting.Read(value) == "0";

    /// <summary>What's left of a level's word when Foyer starts without what's stored: only what turns something off, or nothing.</summary>
    public static Said? OnlyOff(Setting setting, Said? said) =>
        IsOff(setting, said?.Value) ? new(said!.Value, Locked: said.Locked) : setting.NoneIsOff && said?.Most == 0 ? new(Most: 0) : null;

    /// <param name="said">What each level says for whoever it's asked for; a level that says nothing may be left out.</param>
    /// <param name="followed">What's in force for them of the setting it follows.</param>
    public static Worked Work(Setting setting, IReadOnlyDictionary<From, Said> said, string? followed = null)
    {
        var bounds = Bounds.Of(setting);
        From? locked = null;
        var values = new List<(From Of, string Value)> { (From.Usual, setting.Usual) };
        if (followed is not null && setting.Read(followed) is { } follows) values.Add((From.Followed, follows));
        for (var from = From.Files; from <= From.Device; from++)
        {
            if (!said.TryGetValue(from, out var level) || !Counts(setting, from)) continue;
            if (locked is not null)
            {
                // A lock on what narrows says how much there may be, never that nobody may have less: turned off for a child, it stays off for her.
                if (setting.Narrowing && Holds(setting, from) && setting.Read(level.Value) == "false") values.Add((from, "false"));
                continue;
            }

            bounds = bounds.Narrowed(setting, level, from);
            if ((Holds(setting, from) || FixedAt(from, level)) && setting.Read(level.Value) is { } value) values.Add((from, value));
            if (level.Locked) locked = from;
        }

        if (setting.Narrowing) return Narrow(setting, values, bounds, locked);
        string? asked = null;
        for (var i = values.Count - 1; i >= 0; i--)
        {
            var (of, value) = values[i];
            var fits = bounds.Fit(setting, value);
            if (fits != value) asked ??= value;
            if (fits is not null) return new(fits, of, bounds, locked, asked);
        }

        // Only a choice gets here, when even the usual one isn't offered any more.
        return new(bounds.Choices![0], From.Usual, bounds, locked, asked);
    }

    /// <summary>On below only while it's on above. The highest level it can be set at takes the place of what's usual; each one under that can only turn it off.</summary>
    private static Worked Narrow(Setting setting, List<(From Of, string Value)> values, Bounds bounds, From? locked)
    {
        var top = setting.Highest switch { SettingLevel.Platform => From.Platform, SettingLevel.Household => From.Household, SettingLevel.Subject => From.Subject, _ => From.Person };
        var (of, value) = values.Last(v => v.Of <= top);
        foreach (var (from, below) in values.Where(v => v.Of > top)) if (value == "true" && below == "false") (of, value) = (from, below);
        var lowest = values[^1];
        return new(value, of, bounds, locked, lowest.Of > top && lowest.Value != value ? lowest.Value : null);
    }

    /// <summary>What's wrong with an order that names one twice, which is otherwise read as the first of them: a page that changed what was picked without a word would look broken.</summary>
    public static string? Twice(Setting setting, string value) =>
        setting.Kind == SettingKind.Order && value.Split(',', StringSplitOptions.TrimEntries).CountBy(v => v).Any(c => c.Value > 1) ? $"{SettingRefusal.Named(setting)}: each may appear only once." : null;

    /// <summary>Whether they may set it there. An assistant may read settings and never change one.</summary>
    /// <param name="own">For a person's: whether it's their own.</param>
    /// <param name="childs">For a person's: whether it's a child's.</param>
    /// <param name="limits">Whether it's only what those below may have that changes: whoever runs Foyer may cap or lock what isn't theirs to choose.</param>
    public static bool MaySet(Setting setting, From at, Asker who, bool own = false, bool childs = false, bool limits = false) => !who.IsAssistant && (limits ? Counts(setting, at) : Holds(setting, at)) && at switch
    {
        From.Platform => who.Runs,
        From.Household or From.Subject => who.Standing == Standing.Adult && (setting.Needs is null || who.May.Contains(setting.Needs)),
        From.Person => own ? who.Standing switch { Standing.Adult => true, Standing.Child => setting.Children, _ => setting.Guests } : who.Standing == Standing.Adult && childs,
        _ => false,
    };

    /// <summary>Why a value can't be kept at a level, or null when it can. What it's held to is what the levels above say, whatever those below do.</summary>
    /// <param name="above">What the levels say, that one and those below left out or not.</param>
    public static string? Refusal(Setting setting, From at, string value, IReadOnlyDictionary<From, Said> above)
    {
        if (setting.Takes == Takes.Converts) return $"{SettingRefusal.Named(setting)} changes what's already recorded, so it's changed where those records are.";
        if (!Holds(setting, at) && !(Counts(setting, at) && above.TryGetValue(at, out var own) && FixedAt(at, own))) return $"{SettingRefusal.Named(setting)} isn't set there.";
        // Only a cap of this level's own, never its lock: whoever locked it may still change it.
        var over = above.Where(a => a.Key < at || a.Key == at).ToDictionary(a => a.Key, a => a.Key == at ? a.Value with { Value = null, Locked = false } : a.Value);
        var there = Work(setting, over);
        if (setting.Read(value) is not { } kept) return SettingRefusal.Of(setting, value, there.Bounds, at);
        // Off is always theirs to say of what narrows, and on again where it's on above.
        if (there.Locked is { } by && !(setting.Narrowing && (kept == "false" || there.Value == "true"))) return by >= From.Household ? $"{SettingRefusal.Named(setting)} is fixed for the home." : $"{SettingRefusal.Named(setting)} is fixed by whoever runs Foyer.";
        if (there.Bounds.Fit(setting, kept) != kept) return SettingRefusal.Of(setting, value, there.Bounds, at);
        return null;
    }

    /// <summary>What's wrong with the limits a level says, or null. They only ever tighten what the setting could be.</summary>
    public static string? Unfit(Setting setting, From at, Said said)
    {
        if (said with { Value = null } is { IsNothing: true }) return null;
        if ((SettingLevel)((int)at - (int)From.Platform) >= setting.Lowest) return $"{SettingRefusal.Named(setting)} is set nowhere below that, so there's nothing to limit or fix.";
        if (said.Least is not null || said.Most is not null)
        {
            if (!setting.IsFigure) return $"{SettingRefusal.Named(setting)} has no least or most.";
            var (least, most) = (said.Least ?? setting.Least, said.Most ?? setting.Most);
            if (least < setting.Least || most > setting.Most) return SettingRefusal.Limits(setting);
            if (least > most) return $"{SettingRefusal.Named(setting)} can't have a least that's more than its most.";
        }

        if (said.Choices is { } only)
        {
            if (setting.Kind is not (SettingKind.Choice or SettingKind.Weekday)) return $"{SettingRefusal.Named(setting)} has no choices to limit it to.";
            if (only.All(string.IsNullOrEmpty)) return $"{SettingRefusal.Named(setting)} needs at least one choice left.";
            if (only.Any(c => setting.Choices!.All(known => known.Value != c))) return SettingRefusal.Limits(setting);
        }
        return null;
    }
}
