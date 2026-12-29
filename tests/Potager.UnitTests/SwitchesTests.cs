using Potager.Rules;
using Potager.Web;

namespace Potager.UnitTests;

public class SwitchesTests
{
    /// <summary>In search and among what was changed there's nothing beside it to say what it's about.</summary>
    [Fact]
    public void A_title_says_by_itself_what_its_about()
    {
        string Title(string id) => GardenSettings.All.Single(s => s.Id == id).Title;
        Assert.Contains("sow", Title("potager.sow_soon"));
        Assert.Contains("map", Title("potager.map_undo_for"));
    }

    [Fact]
    public void Everything_is_on_until_someone_turns_it_off_and_only_wicking_boxes_ask_first()
    {
        Assert.Equal(["potager.seeds", "potager.map", "potager.wicking", "potager.spraying"], Switches.All.Select(f => f.Id));
        Assert.All(Switches.All, f => Assert.True(f.On && !f.ForEach));
        Assert.Equal([Switches.Wicking], Switches.All.Where(f => f.AsksFirst).Select(f => f.Id));
        // The switch says what being off doesn't hide.
        var spraying = Switches.All.Single(f => f.Id == Switches.Spraying).Description;
        Assert.Contains("\"No picking until\" and \"check the label\" still show", spraying, StringComparison.Ordinal);
    }

    [Fact]
    public void A_setting_is_with_the_feature_its_used_by()
    {
        Assert.Equal(["potager.spray_wind", "potager.spray_gust", "potager.spray_rain_free", "potager.spray_again", "potager.spray_waits", "potager.spray_tell_before", "potager.spray_tell_from", "potager.spray_tell_evening", "potager.spray_tell_to"], GardenSettings.All.Where(s => s.Feature == Switches.Spraying).Select(s => s.Id));
        Assert.Equal(["potager.shade_day", "potager.map_steps", "potager.map_turn", "potager.copy_gap", "potager.map_undo", "potager.map_undo_for"], GardenSettings.All.Where(s => s.Feature == Switches.Map).Select(s => s.Id));
        Assert.Equal(["potager.low_mark", "potager.fill_sooner", "potager.hot_day", "potager.forecast_days"], GardenSettings.All.Where(s => s.Feature == Switches.Wicking).Select(s => s.Id));
        Assert.Equal(["potager.use_this_season"], GardenSettings.All.Where(s => s.Feature == Switches.Seeds).Select(s => s.Id));
        var info = new PotagerModule().Info;
        Assert.Equal(["/potager/spray"], info.Tabs.Where(t => t.Feature is not null).Select(t => t.Path));
        Assert.Equal([("fill", Switches.Wicking), ("spray", Switches.Spraying)], info.Notifications!.Where(k => k.Feature is not null).Select(k => (k.Id, k.Feature!)));
    }

    [Fact]
    public void The_boxes_nothing_would_remind_of_are_named_with_why()
    {
        static WickingOff.Box Box(int n, bool days, bool growing = true) => new($"{n}", $"Box {n}", days, growing);
        const string Jobs = "Watering is only in Jobs: no notification.";
        Assert.Null(WickingOff.Of([], true));
        Assert.Equal(new WhatChanges(Jobs), WickingOff.Of([Box(1, true)], true));
        Assert.Equal(new WhatChanges("Nothing will remind you to water Box 1: it has no days set. " + Jobs, "/potager/beds/1/edit", "Set its days"), WickingOff.Of([Box(1, false)], true));
        var two = WickingOff.Of([Box(1, false), Box(3, false)], true)!;
        Assert.Equal(("Nothing will remind you to water Box 1 and Box 3: they have no days set. " + Jobs, "/potager/garden"), (two.Says, two.Link));
        // Its days are never up while nothing's in it.
        Assert.Equal(new WhatChanges("Nothing is recorded as growing in Box 2, so nothing will remind you to water it. " + Jobs, "/potager/plantings/new?bed=2", "Record what's in it"), WickingOff.Of([Box(2, true, false)], true));
        Assert.StartsWith("Nothing will remind you to water Box 1: it has no days set. Nothing is recorded as growing in Box 1 and Box 2, so nothing will remind you to water them.",
            WickingOff.Of([Box(1, false, false), Box(2, true, false)], true)!.Says, StringComparison.Ordinal);
        // Only whoever may do it is sent to.
        Assert.Equal((null, null), (WickingOff.Of([Box(1, false)], false)!.Link, WickingOff.Of([Box(1, false)], false)!.LinkTitle));
    }

    [Fact]
    public void What_a_phone_sends_for_something_turned_off_stays_on_it_saying_why()
    {
        // As the API answers for a feature that's off: a reason, and no field.
        var off = Later.Refused("/potager/jobs", new ApiValidationException(Switches.Says(Switches.Wicking), new Dictionary<string, string>()));
        Assert.Equal("/potager/jobs?error=Wicking boxes is turned off in Foyer's settings.&keep=1", Uri.UnescapeDataString(off));
        Assert.DoesNotContain("keep", Later.Refused("/potager/harvests/new", new ApiValidationException("No.", new Dictionary<string, string> { ["amount"] = "How much?" })), StringComparison.Ordinal);
    }
}
