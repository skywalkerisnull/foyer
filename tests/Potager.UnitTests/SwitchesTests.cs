using Potager.Rules;
using Potager.Web;

namespace Potager.UnitTests;

public class SwitchesTests
{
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
        Assert.Equal(["potager.spray_wind", "potager.spray_gust", "potager.spray_rain_free", "potager.spray_again"], GardenSettings.All.Where(s => s.Feature == Switches.Spraying).Select(s => s.Id));
        Assert.Equal(["potager.shade_day"], GardenSettings.All.Where(s => s.Feature == Switches.Map).Select(s => s.Id));
        var info = new PotagerModule().Info;
        Assert.Equal(["/potager/spray"], info.Tabs.Where(t => t.Feature is not null).Select(t => t.Path));
        Assert.Equal([("fill", Switches.Wicking), ("spray", Switches.Spraying)], info.Notifications!.Where(k => k.Feature is not null).Select(k => (k.Id, k.Feature!)));
    }

    [Fact]
    public void The_boxes_nothing_would_remind_of_are_named()
    {
        Assert.Null(WickingOff.Of([], true));
        Assert.Equal(new WhatChanges("Nothing will remind you to water Box 1: it has no days set.", "/potager/beds/7/edit", "Set its days"), WickingOff.Of([("7", "Box 1")], true));
        var two = WickingOff.Of([("7", "Box 1"), ("9", "Box 3")], true)!;
        Assert.Equal(("Nothing will remind you to water Box 1 and Box 3: they have no days set.", "/potager/garden"), (two.Says, two.Link));
        // Only whoever may set them is sent to do it.
        Assert.Equal((null, null), (WickingOff.Of([("7", "Box 1")], false)!.Link, WickingOff.Of([("7", "Box 1")], false)!.LinkTitle));
    }

    [Fact]
    public void What_a_phone_sends_for_something_turned_off_stays_on_it_saying_why()
    {
        // As the API answers for a feature that's off: a reason, and no field.
        var off = Later.Refused("/potager/jobs", new ApiValidationException(Switches.Says(Switches.Wicking), new Dictionary<string, string>()));
        Assert.Equal("/potager/jobs?error=Wicking boxes is turned off in Foyer's settings.&keep=1", Uri.UnescapeDataString(off));
        Assert.EndsWith("&keep=1", Later.Refused("/potager/harvests/new", new ApiValidationException("No.", new Dictionary<string, string> { ["save_seed"] = Switches.Says(Switches.Seeds) })), StringComparison.Ordinal);
        Assert.DoesNotContain("keep", Later.Refused("/potager/harvests/new", new ApiValidationException("No.", new Dictionary<string, string> { ["amount"] = "How much?" })), StringComparison.Ordinal);
    }
}
