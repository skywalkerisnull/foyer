using System.Text.Json.Nodes;
using Google.Protobuf.Reflection;
using Mise.Contracts.Cooking.V1;
using Mise.Server.Cooking;

namespace Mise.Server.Web;

/// <summary>How cooking goes for whoever is looking, as they or the home chose (<see cref="MiseSettings"/>). The scripts have it too: on the page (<c>CookSounds</c>), and in what a phone keeps.</summary>
public sealed record CookWays
{
    /// <summary>When a meal with no time of its own is eaten, and until when "Eat at a set time" is what a sheet starts on.</summary>
    public TimeOnly EatAt { get; init; } = MiseSettings.EatAt.Usually();
    /// <summary>When the early parts of a meal cooked over days start, where their waits allow it.</summary>
    public TimeOnly EarlyStepsAt { get; init; } = MiseSettings.EarlyStepsAt.Usually();
    public HeatingUp Heats { get; init; } = HeatingUp.Usual;
    /// <summary>Whether pizza sizes are said in inches.</summary>
    public bool Inches { get; init; }
    /// <summary>How roasts are liked, where their guide offers it; unspecified when nobody has chosen.</summary>
    public Doneness Liked { get; init; } = RoastCalculator.Liked(MiseSettings.Doneness.Usually());
    public TimeSpan AlarmEvery { get; init; } = MiseSettings.AlarmEvery.Usually();
    public TimeSpan AlarmFor { get; init; } = MiseSettings.AlarmFor.Usually();
    /// <summary>"quiet", "usual" or "loud".</summary>
    public string Loud { get; init; } = MiseSettings.ChimeLoud.Usually();

    /// <summary>Whether the screen stays on in cook mode and while a timer runs.</summary>
    public bool ScreenOn { get; init; } = MiseSettings.ScreenOn.Usually();
    /// <summary>How many minutes before the time to eat Finish asks first; 0 never does.</summary>
    public int FinishAsks { get; init; } = MiseSettings.FinishAsks.Usually();

    /// <summary>Minutes a timer that's done is given with one press.</summary>
    public int TimerMore { get; init; } = MiseSettings.TimerMore.Usually();
    /// <summary>Whether finishing has a box for what to change next time.</summary>
    public bool AskNextTime { get; init; } = MiseSettings.AskNextTime.Usually();

    public static CookWays Usual { get; } = new();

    public static CookWays For(HttpContext http) => For(http.RequestServices.GetRequiredService<ISettings>(), http);

    public static CookWays For(ISettings settings, HttpContext? http) => new()
    {
        EatAt = settings.Get(MiseSettings.EatAt, http), EarlyStepsAt = settings.Get(MiseSettings.EarlyStepsAt, http), Heats = HeatingUp.Of(settings), Inches = settings.Inches(), Liked = RoastCalculator.Liked(settings.Get(MiseSettings.Doneness, http)),
        TimerMore = settings.Get(MiseSettings.TimerMore), AskNextTime = settings.Get(MiseSettings.AskNextTime),
        AlarmEvery = settings.Get(MiseSettings.AlarmEvery, http), AlarmFor = settings.Get(MiseSettings.AlarmFor, http), Loud = settings.Get(MiseSettings.ChimeLoud, http), ScreenOn = settings.Get(MiseSettings.ScreenOn, http), FinishAsks = settings.Get(MiseSettings.FinishAsks, http),
    };

    /// <summary>For <c>js/cook-calc.js</c> and <c>js/cook-sound.js</c>, which have no figures of their own but these.</summary>
    public JsonObject ToJson() => new()
    {
        ["clock"] = Wording.Is24Hours ? 24 : 12,
        ["eatAt"] = Plans.ServeTimes.ToText(EatAt),
        ["earlyStepsAt"] = Plans.ServeTimes.ToText(EarlyStepsAt),
        ["ovenHeats"] = Heats.Oven,
        ["airFryerHeats"] = Heats.AirFryer,
        ["inches"] = Inches,
        ["liked"] = CookingReflection.Descriptor.FindTypeByName<EnumDescriptor>("Doneness").FindValueByNumber((int)Liked).Name,
        ["alarmEvery"] = (int)AlarmEvery.TotalSeconds,
        ["alarmFor"] = (int)AlarmFor.TotalSeconds,
        ["loud"] = Loud,
        ["screenOn"] = ScreenOn,
        ["finishAsks"] = FinishAsks,
        ["timerMore"] = TimerMore,
        ["askNextTime"] = AskNextTime,
    };
}
