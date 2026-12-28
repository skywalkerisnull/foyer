namespace Prospera.Server.Transactions;

/// <summary>What Prospera links by itself, as the household chose. A person can always be asked for the rest on the Transfers page.</summary>
public sealed class TransferSettings
{
    public const string Section = "Prospera:Transfers";

    /// <summary>Whether transfers with both sides here, that say what earlier ones did, are linked as they arrive.</summary>
    public bool LinkBothSides { get; set; } = true;

    /// <summary>Whether a side is taken for a transfer by its words alone, when the other account's records don't reach that day.</summary>
    public bool MarkOneSide { get; set; }

    public static IReadOnlyList<Setting> All { get; } =
    [
        Setting.Flag("prospera.link-both-sides", Section + ":" + nameof(LinkBothSides), "Link transfers by themselves",
            "When both sides are in Prospera and earlier ones with the same words were confirmed. Off, they wait on the Transfers page. The other side of one that someone marked is still found.", true),
        Setting.Flag("prospera.mark-one-side", Section + ":" + nameof(MarkOneSide), "Take one side for a transfer by its words",
            "When the other account's file isn't here yet, and the same words went to that account at least three times and never anywhere else. Off, Prospera asks first.", false),
    ];
}
