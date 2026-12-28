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
}
