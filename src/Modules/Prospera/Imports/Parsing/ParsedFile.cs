using Prospera.Server.Infrastructure;

namespace Prospera.Server.Imports.Parsing;

/// <summary>What a bank file holds, in the file's order.</summary>
/// <param name="ClosingBalanceCents">The balance after the file's last transaction, when the file settles it; null when it is for another date.</param>
/// <param name="ImpliedOpeningCents">The balance before its first transaction, worked out from its balances.</param>
public sealed record ParsedFile(IReadOnlyList<ParsedRow> Rows, IReadOnlyList<ProblemRow> Problems, long? ClosingBalanceCents, long? ImpliedOpeningCents)
{
    /// <summary>
    /// Whether its balances can set an account's. They can't when a row wasn't read, as the rest may still join up, and wrongly, nor when a
    /// single row has nothing to be checked against. They are then good enough to check an account by, which only says something.
    /// </summary>
    public bool Settles { get; init; } = true;

    /// <summary>
    /// What the bank says that the account held after the last row, and that row's day. Null when it says nothing, when a row couldn't be read, as its balances may then join up wrongly, or when
    /// no account can hold as much.
    /// </summary>
    public (long Cents, DateOnly On)? LastBalance =>
        Problems.Count == 0 && Rows.Count > 0 && ClosingBalanceCents is { } cents and >= -Fields.MaxCents and <= Fields.MaxCents ? (cents, Rows.Max(r => r.Date)) : null;

    /// <summary>What the file says about the account these rows are from.</summary>
    public FileAccount Account { get; init; } = FileAccount.Unknown;
}

/// <summary>One transaction. Money in is positive.</summary>
/// <param name="Line">
/// What tells it from every other row of the file, problems included: the line it starts on, from 1, or in OFX, where rows can
/// share a line, its place among the transactions.
/// </param>
/// <param name="Description">Without account numbers: see <see cref="AccountNumberReducer"/>.</param>
/// <param name="BankCategory">The bank's own word for its category, without account numbers; null when it gives none.</param>
/// <param name="BankId">The bank's own id, or its SHA-256 when the id could give away an account number.</param>
public sealed record ParsedRow(int Line, DateOnly Date, long AmountCents, string Description, string? BankId, string? BankCategory = null);

/// <summary>A row that can't be imported, numbered as <see cref="ParsedRow"/> is. The reason never quotes the row.</summary>
public sealed record ProblemRow(int Line, string Reason);

/// <summary>The file as a whole can't be imported. The message is for the user and never quotes the file.</summary>
public sealed class ImportFileException(string message) : Exception(message);
