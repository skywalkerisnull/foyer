namespace Mise.Server.Cooking.Help;

/// <summary>What cook mode says when Lumen can't.</summary>
public static class CookHelpWords
{
    public const string Off = "Asking Lumen while cooking is turned off.";
    public const string EnoughToday = "You've asked as many cooking questions as you can today.";
    public const string Busy = "Lumen is still answering your last question.";
    public const string NoPictures = "The model Lumen uses here can't look at photos. Ask in words instead.";
    public const string Lost = "Lumen was cut off before it answered. Try again.";
    public const string MayBeDone = "It may have been done. Have a look before you try again.";

    public static string Of(NoAnswer why) => why switch
    {
        NoAnswer.Off or NoAnswer.NotAgreed => "Lumen isn't on for Mise. An adult can turn it on in Settings.",
        NoAnswer.NoModel => "The model chosen for this isn't there any more. An adult can choose another in Settings.",
        NoAnswer.EnoughToday => "The home has asked as much as it can today.",
        NoAnswer.NothingHidden => "Foyer can't tell which names to keep back just now, so nothing was sent. Try again in a minute.",
        NoAnswer.NobodyAsking or NoAnswer.NotForAssistants => "This is for a person to ask.",
        NoAnswer.TooLong => "That was too long for Lumen. Ask something shorter.",
        NoAnswer.NoPictures => "The model couldn't take the photo. Ask in words instead.",
        NoAnswer.Unreadable => "Lumen's answer didn't make sense, so it isn't shown. Try again.",
        _ => "Lumen isn't answering just now. Try again in a minute.",
    };

    public static string Kept(string choice) => choice switch
    {
        "7" => "Kept for 7 days, for you alone.",
        "30" => "Kept for 30 days, for you alone.",
        "recipe" => "Kept until the recipe is deleted, for you alone.",
        _ => "Kept until this cook is finished, for you alone.",
    };
}
