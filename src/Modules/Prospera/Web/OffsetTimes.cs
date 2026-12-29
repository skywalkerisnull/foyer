using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>A time that an account is, was or will be a loan's offset.</summary>
/// <param name="Version">Of the loan's terms, which a change to it is made from.</param>
/// <param name="Index">Its place among the loan's.</param>
internal sealed record OffsetTime(Account Loan, uint Version, int Index, OffsetPeriod Period)
{
    /// <summary>Its form's address, before /change or /remove.</summary>
    public string Address => $"/prospera/accounts/{Period.AccountId}/offset/{Loan.Id}/{Index}";
}

/// <summary>Every such time of one account, and the loans it could be linked to.</summary>
/// <param name="Times">Newest first.</param>
/// <param name="Open">The open loans with terms.</param>
internal sealed record OffsetTimes(IReadOnlyList<OffsetTime> Times, IReadOnlyList<(Account Loan, AccountTerms Terms)> Open)
{
    public static async Task<OffsetTimes> LoadAsync(ProsperaApiClient api, string accountId, IReadOnlyList<Account> accounts, CancellationToken ct = default)
    {
        var loans = accounts.Where(a => a.IsLoan()).ToList();
        var terms = await Task.WhenAll(loans.Select(l => api.GetAccountTermsAsync(l.Id, ct)));
        var with = loans.Zip(terms).Where(l => l.Second.TermsCase == AccountTerms.TermsOneofCase.Loan).ToList();
        return new(
            [.. with.SelectMany(l => l.Second.Loan.OffsetPeriods.Periods.Index().Where(p => p.Item.AccountId == accountId).Select(p => new OffsetTime(l.First, l.Second.Version, p.Index, p.Item)))
                .OrderByDescending(t => t.Period.To?.ToDay() ?? DateOnly.MaxValue)],
            with.FindAll(l => l.First.ClosedOn is null));
    }

    /// <summary>Whether an open loan has it as an offset now, or will.</summary>
    public bool IsLinked(DateOnly today) => Times.Any(t => t.Loan.ClosedOn is null && !t.Period.IsOver(today));

    /// <summary>Whether an everyday account can be linked. Other loans seldom have an offset, so only a home loan asks for one.</summary>
    public bool HasHomeLoan => Open.Any(l => l.Loan.Kind == AccountKind.Mortgage);

    /// <summary>The time with a loan that <paramref name="day"/> would begin: where the interest check sends someone. Null when there is none.</summary>
    public OffsetTime? Asked(string? loanId, DateOnly? day) => string.IsNullOrEmpty(loanId) ? null : Times.LastOrDefault(t => t.Loan.Id == loanId && t.Loan.ClosedOn is null && !(t.Period.To?.ToDay() < day));
}
