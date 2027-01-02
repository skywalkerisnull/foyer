namespace Foyer.Host.Lumen;

/// <summary>Why something wasn't done, in words for the person. An address has only the code, so a link can't put words of its own on Lumen's page.</summary>
internal static class LumenSays
{
    public const string Off = "Lumen isn't turned on in any part you can open.", Busy = "Lumen is still answering your last question.", Answered = "That has been answered already.",
        PartOff = "Lumen isn't on there any more, so this can't be done from here.", CantCheck = "What this is about can't be looked up just now, so nothing was changed. Try again in a minute.";

    public const string NoModel = "There's no model for this just now: none has been chosen, or the one that was isn't there any more. An adult can choose one in Settings.";

    public const string Afresh = "The names Lumen keeps back may have changed since that was asked, so it won't go as it is. Read it over and send it from the box.";

    public const string Older = "What would go with this may have changed since it was shown, so nothing was sent. Look at it again, then send.";
    public const string Gone = "Who receives this has changed since. Look at who it is now.", NotYours = "You aren't allowed to turn that on. An adult who can open it can.";

    public static string Enough(int aDay) => $"That's today's {aDay} questions. Any that were sent and not answered count too. There are more tomorrow.";

    public const string HomeEnough = "This home has asked as much as it can today. There's more tomorrow.";

    private static readonly Dictionary<string, string> Codes = new() { ["home-enough"] = HomeEnough, ["off"] = Off, ["busy"] = Busy, ["answered"] = Answered, ["part-off"] = PartOff, ["cant-check"] = CantCheck, ["afresh"] = Afresh, ["no-model"] = NoModel, ["older"] = Older, ["gone"] = Gone, ["not-yours"] = NotYours };

    public static string CodeOf(string words) => Codes.FirstOrDefault(c => c.Value == words).Key ?? (words.StartsWith("That's today's", StringComparison.Ordinal) ? "enough" : "no");

    public static string? Of(string? code, int aDay) => code switch
    {
        null or "" => null,
        "enough" => Enough(aDay),
        _ => Codes.GetValueOrDefault(code) ?? "That couldn't be done just now.",
    };
}
