using Prospera.Contracts.V1;

namespace Prospera.Server.Holdings.Reports;

/// <summary>Whether what a person asks to bring in is what the plan lets them. The page asks for each yes; another caller can't pass one over either.</summary>
internal static class ReportAnswer
{
    /// <returns>The field that is wrong and what to do, without a code; null when all is well.</returns>
    public static (string Field, string Why)? Refusal(IReadOnlyList<PlannedSecurity> shares, ConfirmShareReportRequest request, bool isOtherBrokerAccount)
    {
        var (codes, agreed, prices) = (request.Codes.ToHashSet(StringComparer.Ordinal), request.AgreedCodes.ToHashSet(StringComparer.Ordinal), request.PriceCodes.ToHashSet(StringComparer.Ordinal));
        if (codes.Count + prices.Count == 0) return ("codes", "Tick at least one to bring in.");
        var byCode = shares.ToDictionary(s => s.Plan.Code, StringComparer.Ordinal);
        if (codes.Any(c => byCode.GetValueOrDefault(c) is not { CanComeIn: true })) return ("codes", "One of these can't be brought in. Check them again.");
        if (codes.Any(c => byCode[c].NeedsYes && !agreed.Contains(c))) return ("codes", "One of these needs a closer look. Read what it says, and tick it if it is right.");
        if (prices.Any(c => byCode.GetValueOrDefault(c) is not { CanTakeFarPrice: true } share || (share.CanComeIn && !codes.Contains(c)))) return ("price_codes", "A price comes in only with its share. Tick both, or neither.");
        return isOtherBrokerAccount && !request.IsRightAccount ? ("is_right_account", "Say that the account is right, or choose another one.") : null;
    }
}
