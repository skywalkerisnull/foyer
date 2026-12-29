using Prospera.Contracts.V1;
using DaySpan = Prospera.Forecasting.DaySpan;

namespace Prospera.Server.Loans;

/// <summary>A time that an account is a loan's offset: the first and last nights that count.</summary>
/// <param name="From">Null for as long as the records go.</param>
/// <param name="To">Null while it has no end.</param>
internal readonly record struct OffsetNights(Guid Account, DateOnly? From, DateOnly? To)
{
    public DaySpan Days => new(From, To);
}

/// <summary>A time that a loan has an offset.</summary>
internal readonly record struct HeldOffset(Guid Loan, OffsetNights Time);

/// <summary>A time that a closed loan has up to its last night at least, and gives up from the day it closed.</summary>
internal readonly record struct ClosingOffset(Guid Loan, OffsetNights Time, DateOnly ClosedOn);

/// <summary>An account that a loan's row may name.</summary>
/// <param name="HoldsCash">Whether it is of a kind that can be an offset.</param>
/// <param name="Notes">What its own rows say.</param>
internal sealed record OffsetAccount(Guid Id, string? LastFour, bool IsClosed, bool HoldsCash, IReadOnlyList<OffsetNote> Notes);

/// <summary>An offset as the bank's notes have it.</summary>
/// <param name="Account">Null when none or several fit.</param>
/// <param name="NamedOn">The day the loan's row named it.</param>
/// <param name="Reason">Why it can't be one here; Unspecified when it can.</param>
internal sealed record NotedOffsetTime(Guid? Account, string LastFour, DateOnly NamedOn, DateOnly From, DateOnly? To, NotedOffsetReason Reason);

/// <summary>One of them beside the loan's own.</summary>
/// <param name="Current">Those of the loan's that it would replace.</param>
/// <param name="Taken">The time the loan has once it is accepted.</param>
/// <param name="GivenUpBy">The closed loans that still have the account then, and give it up.</param>
internal sealed record ComparedOffset(NotedOffsetTime Noted, NotedEffect Effect, NotedOffsetReason Reason, IReadOnlyList<OffsetNights> Current, OffsetNights Taken, IReadOnlyList<Guid> GivenUpBy)
{
    /// <summary>Whether it gives a first night to one that somebody entered without, and changes nothing they stated.</summary>
    public bool IsFirstDate { get; init; }
}

/// <summary>When accounts were a loan's offsets, worked out from the bank's notes on it and on them.</summary>
internal static class OffsetHistory
{
    /// <summary>How far an account's own note of its first night can be from the day the loan's row named it.</summary>
    public const int MaxDaysApart = 31;

    /// <param name="named">What the loan's rows say, in any order.</param>
    /// <param name="accounts">Every account but the loan.</param>
    public static IReadOnlyList<NotedOffsetTime> Of(IEnumerable<OffsetNote> named, IReadOnlyList<OffsetAccount> accounts)
    {
        var times = new List<NotedOffsetTime>();
        foreach (var note in named.Where(n => n.Kind == OffsetNoteKind.Named).OrderBy(n => n.On).ThenBy(n => n.LastFour, StringComparer.Ordinal))
        {
            var fits = accounts.Where(a => a.LastFour == note.LastFour).ToList();
            // A card or another loan can end in the same digits, but can't be what the bank means.
            if (fits.Exists(a => a.HoldsCash)) fits.RemoveAll(a => !a.HoldsCash);
            var one = fits is [var only] ? only : null;
            // Its own row says the night. Without one, the bank named it on the first.
            var from = one?.Notes.Where(n => n.Kind is OffsetNoteKind.Whole or OffsetNoteKind.Partly && Apart(n.On, note.On) <= MaxDaysApart).OrderBy(n => Apart(n.On, note.On)).ThenBy(n => n.On).FirstOrDefault()?.On ?? note.On;
            // It ends only a time that had begun: the end of an earlier loan's can be the day before this one's first night, or the same day.
            var to = one?.Notes.Where(n => n.Kind == OffsetNoteKind.Ended && n.On > from).Min(n => (DateOnly?)n.On)?.AddDays(-1);
            // Named again while it is one already.
            if (times.Exists(t => t.LastFour == note.LastFour && !(t.To < from))) continue;
            times.Add(new(one?.Id, note.LastFour!, note.On, from, to, one switch
            {
                null => fits.Count == 0 ? NotedOffsetReason.NotFound : NotedOffsetReason.Several,
                { IsClosed: true } => NotedOffsetReason.Closed,
                { HoldsCash: false } => NotedOffsetReason.OtherKind,
                _ when one.Notes.Any(n => n.Kind == OffsetNoteKind.Partly && n.On >= from && !(n.On > to)) => NotedOffsetReason.NotWhole,
                _ => NotedOffsetReason.Unspecified,
            }));
        }

        return times;
    }

    private static int Apart(DateOnly a, DateOnly b) => Math.Abs(a.DayNumber - b.DayNumber);
}

/// <summary>A loan's offsets beside its bank's notes.</summary>
/// <param name="Typed">The loan's own.</param>
internal sealed record OffsetComparison(IReadOnlyList<ComparedOffset> Lines, IReadOnlyList<OffsetNights> Typed)
{
    /// <summary>The loan's offsets with some of the lines accepted. One that somebody entered stays unless a line that replaces it is among them.</summary>
    public IReadOnlyList<OffsetNights> Taking(IEnumerable<ComparedOffset> lines)
    {
        var taken = lines.ToList();
        return InOrder(Typed.Except(taken.SelectMany(l => l.Current)).Concat(taken.Select(l => l.Taken)));
    }

    /// <summary>By account and date, so two lists of the same times are the same.</summary>
    public static IReadOnlyList<OffsetNights> InOrder(IEnumerable<OffsetNights> times) => [.. times.OrderBy(t => t.Account).ThenBy(t => t.From ?? DateOnly.MinValue)];

    /// <param name="entered">The loan's own. Any of them may have been typed, so each counts as if it was.</param>
    /// <param name="elsewhere">Those of every other loan, but for those in <paramref name="closing"/>.</param>
    /// <param name="opened">The loan's first day. Nothing before it is charged, so an earlier first night is the same as this.</param>
    /// <param name="closing">What closed loans give up, as after a refinance. The nights before they closed stay theirs.</param>
    public static OffsetComparison Of(IEnumerable<OffsetNights> entered, IReadOnlyList<NotedOffsetTime> noted, IReadOnlyCollection<OffsetNights> elsewhere, DateOnly opened, IReadOnlyCollection<ClosingOffset>? closing = null)
    {
        var typed = InOrder(entered);
        var lines = noted.Select(Compare).ToList();
        // One that stopped and was named again has two lines for one entry. The entry's end is kept when either has it, and an open one is then open still.
        var undated = lines.Where(l => l.Current is [{ From: null } had] && l.Taken.To == had.To).Select(l => l.Current[0]).ToHashSet();
        return new([.. lines.Select(l => l.Current is [var had] && undated.Contains(had) ? l with { IsFirstDate = true } : l)], typed);

        ComparedOffset Compare(NotedOffsetTime one)
        {
            if (one.Account is not { } account || one.Reason != NotedOffsetReason.Unspecified) return new(one, NotedEffect.NotOffered, one.Reason, [], default, []);
            var time = new OffsetNights(account, one.From, one.To);
            var before = (closing ?? []).Where(c => c.Time.Account == account && c.Time.Days.Overlaps(time.Days)).ToList();
            if (before.Count > 0 && before.Max(c => c.ClosedOn) is var closed && closed > one.From) time = time with { From = closed };
            if (time.To < time.From) return new(one, NotedEffect.NotOffered, NotedOffsetReason.OtherLoan, [], default, []);
            var current = typed.Where(t => t.Account == account && t.Days.Overlaps(time.Days)).ToList();
            // The bank's rows only say that it began. An end that somebody entered is what they know beside that.
            if (time.To is null && current.Count > 0 && current[^1].To is { } ended) time = time with { To = ended };
            if (current is [var same] && Begins(same) == Begins(time) && same.To == time.To) return new(one, NotedEffect.Same, default, [], same, []);
            if (elsewhere.Any(e => e.Account == account && e.Days.Overlaps(time.Days))) return new(one, NotedEffect.NotOffered, NotedOffsetReason.OtherLoan, [], default, []);
            return new(one, current.Count == 0 ? NotedEffect.Added : NotedEffect.Differs, default, current, time, [.. before.Where(c => c.Time.Days.Overlaps(time.Days)).Select(c => c.Loan).Distinct()]);
        }

        DateOnly Begins(OffsetNights time) => time.From is { } from && from > opened ? from : opened;
    }
}
