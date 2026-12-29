using System.Security.Claims;
using Foyer;
using Microsoft.AspNetCore.Http;

namespace Feeding.Module.Auth;

/// <summary>What an adult can give someone or take away (Foyer's ADR-0007). To begin with adults have them all but for clearing out, which nobody has, and children none. Looking needs only the part, but for the camera.</summary>
public static class FeedingPolicies
{
    public const string Log = "feeding.log";
    public const string Medicines = "feeding.medicines";
    public const string Food = "feeding.food";
    public const string Baby = "feeding.baby";
    public const string Lumen = "feeding.lumen";
    public const string Camera = "feeding.camera";
    public const string Clear = "feeding.clear";

    public static IReadOnlyList<Permission> All { get; } =
    [
        new(Log, "Log what happens", "Add, change and delete feeds, sleeps, nappies, doses, measurements, events, solids and reactions."),
        new(Medicines, "Change medicines", "Which there are and how often they may be given, and the formula guide's settings."),
        new(Food, "Look after foods and the plan", "Foods, meals, and what's planned."),
        new(Baby, "Change the baby's details", "The name, date of birth and sex, which the formula guide and the growth curves go by, and notes on allergies and conditions."),
        new(Lumen, "Ask Lumen", "It's off in Feeding for now, and nothing is sent. This is for what was asked before: keeping, deleting and restoring it, and saving what it drafted, which needs the permission for that too."),
        new(Camera, "Watch the camera", "The baby's room, live, with its sound. Without this, Feeding shows no sign of a camera.", Assistants: false),
        new(Clear, "Clear out deleted records", $"Takes away for good what was deleted over {Api.Clearing.Days} days ago. It can't be undone, so nobody has this to begin with, and only an adult can use it.", Assistants: false, StartsOff: true),
    ];
}

/// <summary>What the person asking may change. The API decides, whatever a page offers.</summary>
public sealed class Rights(IHttpContextAccessor accessor, IFeatures features)
{
    private ClaimsPrincipal? User => accessor.HttpContext?.User;

    public bool Log => User?.May(FeedingPolicies.Log) == true;
    public bool Medicines => User?.May(FeedingPolicies.Medicines) == true;
    public bool Food => User?.May(FeedingPolicies.Food) == true;

    public bool Baby => User?.May(FeedingPolicies.Baby) == true;
    public bool Lumen => User?.May(FeedingPolicies.Lumen) == true;
    /// <summary>With it turned off it's nobody's: neither a page nor a link, and whoever is watching stops.</summary>
    public bool Camera => features.On(Switches.Camera) && User?.May(FeedingPolicies.Camera) == true;
    public bool Clear => User is { } user && user.IsAdult() && user.May(FeedingPolicies.Clear);

    public bool May(string permission) => User?.May(permission) == true;

    public void NeedLumen()
    {
        if (!Lumen) throw new ApiForbiddenException();
    }

    /// <summary>Not there, rather than not theirs: they aren't told there is one.</summary>
    public void NeedCamera()
    {
        if (!Camera) throw new ApiNotFoundException();
    }

    /// <summary>By the kind of form.</summary>
    public bool Change(string kind) => kind switch { "medicine" or "formula" => Medicines, "food" or "recipe" or "plan" => Food, "baby" => Baby, "clear" => Clear, _ => Log };

    /// <summary>For a page that is only a form: the shell then says it isn't theirs to change.</summary>
    public void Need(string kind)
    {
        if (!Change(kind)) throw new ApiForbiddenException();
    }
}
