using Foyer.Host.Home;

namespace Foyer.UnitTests;

/// <summary>How a value is worked out from what each level says (ADR-0019), and who may set one.</summary>
public sealed class SettingRulesTests
{
    private static readonly Setting<int> Seats = Setting.Number("odd.seats", "Odd:Seats", "Seats", "At the table.", 4, 1, 50) with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Person };
    private static readonly Setting<string> Style = Setting.Choice("odd.style", null, "Style", "How.", "a", [("a", "A"), ("b", "B"), ("c", "C")]) with { Lowest = SettingLevel.Person };

    private static Worked Of(Setting setting, params (From At, Said Says)[] said) => SettingRules.Work(setting, said.ToDictionary(s => s.At, s => s.Says));

    [Fact]
    public void The_lowest_level_that_says_wins()
    {
        Assert.Equal(("4", From.Usual), (Of(Seats).Value, Of(Seats).Of));
        (From, Said)[] all = [(From.Files, new("5")), (From.Platform, new("6")), (From.Household, new("7")), (From.Person, new("8"))];
        for (var i = 1; i <= all.Length; i++)
        {
            var worked = Of(Seats, all[..i]);
            Assert.Equal((all[i - 1].Item2.Value, all[i - 1].Item1), (worked.Value, worked.Of));
        }
    }

    [Fact]
    public void A_level_the_setting_doesnt_have_isnt_heard()
    {
        var homes = Seats with { Highest = SettingLevel.Household, Lowest = SettingLevel.Household };
        Assert.Equal("7", Of(homes, (From.Platform, new("6")), (From.Household, new("7")), (From.Subject, new("8")), (From.Person, new("9")), (From.Device, new("10"))).Value);
        // Whoever runs Foyer has no value of their own there, and may still cap it.
        Assert.Equal("4", Of(homes, (From.Platform, new("6"))).Value);
        Assert.Equal("3", Of(homes, (From.Platform, new(Most: 3))).Value);
        // Nor does the home of what's Foyer's alone.
        Assert.Equal("6", Of(Seats with { Lowest = SettingLevel.Platform }, (From.Platform, new("6")), (From.Household, new("7"))).Value);
    }

    [Fact]
    public void A_lock_hides_what_is_below_and_gives_it_back()
    {
        var locked = Of(Seats, (From.Files, new("5", Locked: true)), (From.Household, new("7", Most: 2)), (From.Person, new("8")));
        Assert.Equal(("5", From.Files, From.Files), (locked.Value, locked.Of, locked.Locked!.Value));
        Assert.Equal("8", Of(Seats, (From.Files, new("5")), (From.Household, new("7")), (From.Person, new("8"))).Value);
        // With nothing said there, it's what's usual that is settled.
        Assert.Equal("4", Of(Seats, (From.Household, new(Locked: true)), (From.Person, new("8"))).Value);
    }

    [Fact]
    public void A_figure_over_a_cap_takes_the_nearest_and_is_remembered()
    {
        var capped = Of(Seats, (From.Platform, new(Most: 30)), (From.Household, new("50")));
        Assert.Equal(("30", From.Household, "50", 30), (capped.Value, capped.Of, capped.Asked, capped.Bounds.Most));
        Assert.Equal("10", Of(Seats, (From.Platform, new(Least: 10)), (From.Household, new("2"))).Value);
        Assert.Null(Of(Seats, (From.Platform, new(Most: 30)), (From.Household, new("30"))).Asked);
        // What's usual is held to it too.
        Assert.Equal("3", Of(Seats, (From.Platform, new(Most: 3))).Value);
        var at = Setting.TimeOfDay("odd.at", null, "At", "When.", new(17, 0)) with { Lowest = SettingLevel.Person };
        Assert.Equal("20:00", Of(at, (From.Household, new(Most: 20 * 60)), (From.Person, new("22:30"))).Value);
    }

    [Fact]
    public void A_choice_thats_not_offered_is_passed_over()
    {
        var fewer = Of(Style, (From.Household, new("b", Choices: ["a", "b"])), (From.Person, new("c")));
        Assert.Equal(("b", From.Household, "c"), (fewer.Value, fewer.Of, fewer.Asked));
        // When even what's usual isn't: the first that is.
        Assert.Equal("c", Of(Style, (From.Household, new(Choices: ["c"]))).Value);
    }

    [Fact]
    public void Tighter_never_reaches_outside_what_is_above()
    {
        var worked = Of(Seats, (From.Platform, new(Least: 5, Most: 20)), (From.Household, new(Least: 1, Most: 40)));
        Assert.Equal((5, 20), (worked.Bounds.Least, worked.Bounds.Most));
        // One that leaves nothing says nothing.
        Assert.Equal((5, 20), (Of(Seats, (From.Platform, new(Least: 5, Most: 20)), (From.Household, new(Least: 30))).Bounds is var b ? (b.Least, b.Most) : default));
        Assert.Equal(["a", "b", "c"], Of(Style, (From.Household, new(Choices: ["gone"]))).Bounds.Choices!);
    }

    [Theory]
    [InlineData("99")]
    [InlineData("many")]
    [InlineData("")]
    public void What_it_can_never_be_is_passed_over(string value) => Assert.Equal(("7", From.Household), Of(Seats, (From.Household, new("7")), (From.Person, new(value))) is var w ? (w.Value, w.Of) : default);

    [Fact]
    public void Until_somebody_sets_it_it_follows_another()
    {
        var none = new Dictionary<From, Said>();
        Assert.Equal(("9", From.Followed), SettingRules.Work(Seats, none, "9") is var w ? (w.Value, w.Of) : default);
        Assert.Equal("5", SettingRules.Work(Seats, new Dictionary<From, Said> { [From.Files] = new("5") }, "9").Value);
        Assert.Equal("4", SettingRules.Work(Seats, none, "99").Value);
    }

    /// <summary>A feature: what the home has takes the place of what's usual, and a child's can only turn it off.</summary>
    [Theory]
    [InlineData("false", "true", null, true)]
    [InlineData("true", "false", "true", false)]
    [InlineData(null, null, "false", false)]
    [InlineData("false", null, "true", false)]
    [InlineData(null, "true", "false", false)]
    [InlineData(null, null, null, true)]
    public void One_that_narrows_is_on_only_while_its_on_above(string? files, string? home, string? child, bool on)
    {
        var feature = Setting.Flag("odd.thing", null, "Thing", "One.", on: true) with { Lowest = SettingLevel.Subject, Narrowing = true };
        Assert.Equal(on ? "true" : "false", Of(feature, (From.Files, new(files)), (From.Household, new(home)), (From.Subject, new(child))).Value);
    }

    /// <summary>Fixed by the server's files or by the home, a feature is still off for whoever it was turned off for, can be turned off for her, and on again; and it's never on where it's fixed off.</summary>
    [Theory]
    [InlineData(From.Files)]
    [InlineData(From.Platform)]
    [InlineData(From.Household)]
    public void A_lock_never_turns_a_feature_on_for_someone(From by)
    {
        var feature = Setting.Flag("odd.thing", null, "Thing", "One.", on: true) with { Lowest = SettingLevel.Subject, Narrowing = true };
        var fixedOn = new Dictionary<From, Said> { [by] = new(Locked: true) };
        Assert.Equal("true", SettingRules.Work(feature, fixedOn).Value);
        Assert.Null(SettingRules.Refusal(feature, From.Subject, "false", fixedOn));
        var hers = new Dictionary<From, Said>(fixedOn) { [From.Subject] = new("false") };
        Assert.Equal(("false", From.Subject, by), SettingRules.Work(feature, hers) is var w ? (w.Value, w.Of, w.Locked!.Value) : default);
        Assert.Null(SettingRules.Refusal(feature, From.Subject, "true", hers));

        var fixedOff = new Dictionary<From, Said> { [From.Files] = new("false", Locked: true), [From.Household] = new("true"), [From.Subject] = new("true") };
        Assert.Equal("false", SettingRules.Work(feature, fixedOff).Value);
        Assert.NotNull(SettingRules.Refusal(feature, From.Household, "true", fixedOff));
        Assert.NotNull(SettingRules.Refusal(feature, From.Subject, "true", fixedOff));
    }

    private static Asker Who(Standing standing, bool runs = false, bool assistant = false, bool may = true) => new(standing, runs, assistant, new HashSet<string>(may ? ["odd.change"] : []));

    [Fact]
    public void Who_may_set_one()
    {
        var adult = Who(Standing.Adult);
        Assert.False(SettingRules.MaySet(Seats, From.Platform, adult));
        Assert.True(SettingRules.MaySet(Seats, From.Platform, Who(Standing.Adult, runs: true)));
        Assert.True(SettingRules.MaySet(Seats, From.Household, adult));
        Assert.False(SettingRules.MaySet(Seats with { Needs = "odd.change" }, From.Household, Who(Standing.Adult, may: false)));
        Assert.False(SettingRules.MaySet(Seats, From.Household, Who(Standing.Child)));
        Assert.False(SettingRules.MaySet(Seats, From.Household, Who(Standing.Guest)));
        var homes = Seats with { Highest = SettingLevel.Household };
        Assert.False(SettingRules.MaySet(homes, From.Platform, Who(Standing.Adult, runs: true)));
        Assert.True(SettingRules.MaySet(homes, From.Platform, Who(Standing.Adult, runs: true), limits: true));
        Assert.False(SettingRules.MaySet(homes, From.Platform, adult, limits: true));
        Assert.False(SettingRules.MaySet(homes, From.Household, Who(Standing.Child), limits: true));
        Assert.False(SettingRules.MaySet(Seats, From.Files, Who(Standing.Adult, runs: true)));

        Assert.True(SettingRules.MaySet(Seats, From.Person, adult, own: true));
        Assert.True(SettingRules.MaySet(Seats, From.Person, adult, childs: true));
        Assert.False(SettingRules.MaySet(Seats, From.Person, adult)); // another adult's
        Assert.False(SettingRules.MaySet(Seats, From.Person, Who(Standing.Child), own: true, childs: true));
        Assert.True(SettingRules.MaySet(Seats with { Children = true }, From.Person, Who(Standing.Child), own: true, childs: true));
        Assert.False(SettingRules.MaySet(Seats with { Children = true }, From.Person, Who(Standing.Child), childs: true)); // a sister's
        Assert.False(SettingRules.MaySet(Seats with { Children = true }, From.Person, Who(Standing.Guest), own: true));
        Assert.True(SettingRules.MaySet(Seats with { Guests = true }, From.Person, Who(Standing.Guest), own: true));
    }

    [Fact]
    public void Why_one_cant_be_kept()
    {
        static string? No(Setting setting, From at, string value, params (From At, Said Says)[] above) => SettingRules.Refusal(setting, at, value, above.ToDictionary(a => a.At, a => a.Says));
        Assert.Null(No(Seats, From.Household, "6"));
        Assert.Contains("has to be from", No(Seats, From.Household, "51"));
        Assert.Contains("isn't set there", No(Seats, From.Subject, "6"));
        Assert.Contains("can't be that here", No(Seats, From.Household, "31", (From.Platform, new(Most: 30))));
        Assert.Contains("whoever runs Foyer", No(Seats, From.Household, "6", (From.Files, new(Locked: true))));
        Assert.Contains("for the home", No(Seats, From.Person, "6", (From.Household, new(Locked: true))));
        // Whoever locked it may still change it, and what's said lower down is no matter.
        Assert.Null(No(Seats, From.Household, "6", (From.Household, new("5", Locked: true)), (From.Person, new(Locked: true, Most: 2))));
        Assert.Contains("already recorded", No(Seats with { Takes = Takes.Converts }, From.Household, "6"));
    }

    [Fact]
    public void Whoever_runs_foyer_may_fix_the_homes_at_something()
    {
        var homes = Seats with { Highest = SettingLevel.Household, Lowest = SettingLevel.Person };
        var fixedAt = Of(homes, (From.Files, new("5")), (From.Platform, new("6", Locked: true)), (From.Household, new("7")), (From.Person, new("8")));
        Assert.Equal(("6", From.Platform, From.Platform), (fixedAt.Value, fixedAt.Of, fixedAt.Locked!.Value));
        Assert.Null(SettingRules.Refusal(homes, From.Platform, "6", new Dictionary<From, Said> { [From.Platform] = new("6", Locked: true) }));
        // But never choose it for them and leave it open.
        Assert.NotNull(SettingRules.Refusal(homes, From.Platform, "6", new Dictionary<From, Said> { [From.Platform] = new("6") }));
        Assert.NotNull(SettingRules.Refusal(homes, From.Household, "7", new Dictionary<From, Said> { [From.Platform] = new("6", Locked: true) }));
        // Nor fix it at more than the server's files allow, or more than their own cap.
        Assert.NotNull(SettingRules.Refusal(homes, From.Platform, "9", new Dictionary<From, Said> { [From.Platform] = new("9", Most: 8, Locked: true) }));
        // The home has no such way: a lock of its own is only ever at what it chose.
        Assert.Equal("7", Of(homes, (From.Household, new("7", Locked: true)), (From.Person, new("8"))).Value);
    }

    [Fact]
    public void Limits_only_tighten_and_only_where_theres_somebody_below()
    {
        var homes = Seats with { Highest = SettingLevel.Household, Lowest = SettingLevel.Household };
        foreach (var good in new Said[] { new(), new(Most: 30), new(Least: 2, Most: 2), new(Locked: true), new("4", Locked: true) }) Assert.Null(SettingRules.Unfit(homes, From.Platform, good));
        foreach (var bad in new Said[] { new(Most: 51), new(Least: 0), new(Least: 9, Most: 8), new(Least: 51), new(Choices: ["a"]) }) Assert.NotNull(SettingRules.Unfit(homes, From.Platform, bad));
        Assert.NotNull(SettingRules.Unfit(homes, From.Household, new(Locked: true)));
        Assert.NotNull(SettingRules.Unfit(homes with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform }, From.Platform, new(Most: 30)));
        Assert.Null(SettingRules.Unfit(Style, From.Platform, new(Choices: ["a", "c"])));
        foreach (var bad in new Said[] { new(Choices: []), new(Choices: ["a", "z"]), new(Most: 1) }) Assert.NotNull(SettingRules.Unfit(Style, From.Platform, bad));
    }

    [Fact]
    public void The_same_said_twice_is_one_word()
    {
        Assert.Equal(new Said(Choices: ["a", "b"]), new Said(Choices: ["a", "b"]));
        Assert.Equal(new Said(Choices: ["a", "b"]).GetHashCode(), new Said(Choices: ["a", "b"]).GetHashCode());
        Assert.NotEqual(new Said(Choices: ["a", "b"]), new Said(Choices: ["a"]));
        Assert.NotEqual(new Said(Choices: ["a"]), new Said());
    }

    [Fact]
    public void Whats_tried_first_is_whoever_runs_foyers_and_in_use_at_once()
    {
        var risky = Seats with { Lowest = SettingLevel.Platform, Risky = true };
        Assert.Null(risky.Fault);
        Assert.NotNull((risky with { Takes = Takes.Restart }).Fault);
        Assert.NotNull((risky with { Lowest = SettingLevel.Household }).Fault);
    }
}
