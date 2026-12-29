using Microsoft.AspNetCore.Http;

namespace Foyer;

/// <summary>The home's own settings that its parts read too (ADR-0019). Declared by Foyer; a part only ever asks.</summary>
public static class HouseSettings
{
    /// <summary>How times are written, on every page and in what's sent to a phone. Feeding's own has 24 hours whatever this says.</summary>
    public static Setting<string> Clock { get; } =
        Setting.Choice("home.clock", "Home:Clock", "12 or 24 hour clock", "How times are shown. Feeding has its own.", "12", [("12", "12 hours, 5:30 pm"), ("24", "24 hours, 17:30")])
            with { Lowest = SettingLevel.Person, Children = true, Guests = true, Group = "Clock and dates", Everyday = true };

    /// <summary>Only what's said beside an amount the home typed itself. A shop's price or a bank's figure has a currency of its own.</summary>
    public static Setting<string> Currency { get; } =
        Setting.Choice("home.currency_sign", "Home:CurrencySign", "Currency sign", "The sign beside what you paid. It changes no amounts. What a bank or a shop says keeps its own.", "$", [("$", "Dollars, $"), ("£", "Pounds, £"), ("€", "Euros, €")]) with { Group = "How it looks" };

    /// <summary>Never empty, and only from the list: a wrong one here could cost a life.</summary>
    public static Setting<string> Emergency { get; } =
        Setting.Choice("home.emergency_number", "Home:EmergencyNumber", "Emergency number", "The one to phone for an ambulance where home is. It's on the pages that say when to.", "000",
            [("000", "000, Australia"), ("111", "111, New Zealand"), ("999", "999, the UK and Ireland"), ("911", "911, the US and Canada"), ("112", "112, Europe")]) with { HoldsAlways = true, Group = "Emergency number", Everyday = true };

    /// <summary>Someone's own, and a phone's or a computer's when it has chosen from the menu. Asked for <see cref="Whom.Asking"/>.</summary>
    public static Setting<string> Theme { get; } =
        Setting.Choice("home.theme", null, "Light or dark", "On every phone and computer you use, but for one where you choose from your menu.", "auto", [("auto", "As the phone or computer is"), ("light", "Light"), ("dark", "Dark")])
            with { Highest = SettingLevel.Person, Lowest = SettingLevel.Device, Cookie = "foyer.theme", Children = true, Guests = true, Group = "How it looks" };

    public static IReadOnlyList<Setting> All { get; } = [Clock, Theme, Currency, Emergency];

    /// <summary>What a page drawn for someone depends on besides what's on it: one that's saved is drawn again when it changes.</summary>
    public static string LookOf(ISettings settings, HttpContext http) => settings.Get(Theme, Whom.Asking(http)) + settings.Get(Clock, Whom.Person(http.User)) + settings.Get(Currency);

    /// <summary>For words written before it's known where home is: a part's <see cref="IModule.ToolsGuide"/>.</summary>
    public const string EmergencyHere = "{emergency number}";
    public static string WithEmergency(string words, ISettings settings) => words.Replace(EmergencyHere, settings.Get(Emergency), StringComparison.Ordinal);
}
