using Prospera.Server.Infrastructure;

namespace Prospera.Server.Transactions;

/// <summary>What makes two transactions one transfer, and a payment to a card what its purchases came to, as the home chose.</summary>
/// <param name="DaysApart">How far apart two banks may date one transfer.</param>
/// <param name="WaitingDays">How long after, or before, a side that is waiting the other side's date may be.</param>
/// <param name="FeePart">What didn't arrive is a fee when it is at most this part of what left: 33 is a thirty-third.</param>
/// <param name="SettleDays">How many days before a payment its purchases are looked for.</param>
/// <param name="OlderDays">The same when a person asks for older ones.</param>
/// <param name="LaterDays">And how many days after it.</param>
public sealed record TransferRules(int DaysApart, int WaitingDays, int FeePart, int SettleDays, int OlderDays, int LaterDays)
{
    public static TransferRules Of(HomeChoices home) => new(home.Get(ProsperaSettings.TransferApart), home.Get(ProsperaSettings.TransferWaits), home.Get(ProsperaSettings.TransferFee),
        home.Get(ProsperaSettings.SettleBefore), home.Get(ProsperaSettings.SettleOlder), home.Get(ProsperaSettings.SettleAfter));

    /// <summary>The rules of a home that chose nothing.</summary>
    public static TransferRules Usually { get; } = new(ProsperaSettings.TransferApart.Usually(), ProsperaSettings.TransferWaits.Usually(), ProsperaSettings.TransferFee.Usually(),
        ProsperaSettings.SettleBefore.Usually(), ProsperaSettings.SettleOlder.Usually(), ProsperaSettings.SettleAfter.Usually());

    /// <summary>What Prospera links and settles by itself goes by. Nothing else of the rules has a say in that.</summary>
    public static ByItself<TransferRules> ByItself(HomeChoices home)
    {
        var chosen = Of(home);
        var usual = chosen with { DaysApart = UsualApart, WaitingDays = UsualWaiting, SettleDays = Usually.SettleDays };
        return new(Between(Math.Min), usual, Between(Math.Max));

        TransferRules Between(Func<int, int, int> which) => chosen with
        {
            DaysApart = which(chosen.DaysApart, usual.DaysApart), WaitingDays = which(chosen.WaitingDays, usual.WaitingDays), SettleDays = which(chosen.SettleDays, usual.SettleDays),
        };
    }

    /// <summary>How long after a marked side the other may be to count as the same money without anyone having linked them. Never longer than usual: the next payment would be taken for this one's.</summary>
    public int JoinedDays => Math.Min(WaitingDays, UsualWaiting);

    /// <summary>In how many days another that fits makes a suggestion unclear. Never fewer than usual, so looking nearer hides none.</summary>
    public int RivalDays => Math.Max(DaysApart, UsualApart);

    private static int UsualApart => Usually.DaysApart;
    private static int UsualWaiting => Usually.WaitingDays;
}
