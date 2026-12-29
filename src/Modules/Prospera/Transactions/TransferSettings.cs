namespace Prospera.Server.Transactions;

/// <summary>What Prospera links by itself, as the home chose. A person can always ask for the rest on the Transfers page.</summary>
internal static class TransferSettings
{
    private const string Section = "Prospera:Transfers:", Group = "Transfers";

    /// <summary>Whether transfers with both sides here, that say what earlier ones did, are linked as they arrive.</summary>
    public static readonly Setting<bool> LinkBothSides = Setting.Flag("prospera.link_both_sides", Section + nameof(LinkBothSides), "Link transfers by themselves",
        "When both sides are in Prospera and earlier ones with the same words were confirmed. Off, they wait on the Transfers page. The other side of one already marked is still found.", on: true) with { Group = Group };

    /// <summary>Whether a side is taken for a transfer by its words alone, when the other account's records don't reach that day.</summary>
    public static readonly Setting<bool> MarkOneSide = Setting.Flag("prospera.mark_one_side", Section + nameof(MarkOneSide), "Take one side for a transfer by its words",
        "When the other account's file isn't here yet, and the same words went to that account at least three times and never anywhere else. Off, Prospera asks first.", on: false) with { Group = Group };

    /// <summary>Whether money that came into an account and left it again at once is zeroed out as it arrives. Off to begin with: the first of a new contribution can look the same, if both sides say the same.</summary>
    public static readonly Setting<bool> PairStraightThrough = Setting.Flag("prospera.pair_straight_through", Section + nameof(PairStraightThrough), "Zero out money that went straight through",
        "When the same amount came into an account and was sent on, and both say the same. The others, and all of them when this is off, wait on the Transfers page.", on: false) with { Group = Group };

    public static IReadOnlyList<Setting> All { get; } = [LinkBothSides, MarkOneSide, PairStraightThrough];
}
