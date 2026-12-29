using System.Globalization;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>Whether what was planned has been seen, which gives a band its edge.</summary>
public enum BandLook { Seen, ToCome, NotSeen }

/// <summary>What the money flow page says of the planned route.</summary>
internal static class PlannedView
{
    public const string Name = "planned";

    /// <summary>The planned movements in the shape the picture draws.</summary>
    public static GetFlowResponse AsFlow(GetFlowResponse flow, HouseholdNames names) => new()
    {
        Period = flow.Period, From = flow.Planned.From, To = flow.Planned.To, Ongoing = flow.Ongoing,
        Movements = { flow.Planned.Movements.Select(m => m.Movement) },
        Accounts = { names.Accounts.Select(a => new FlowAccount { AccountId = a.Id, Name = a.Name, Kind = a.Kind }) },
        Loops = { flow.Planned.Loops },
    };

    /// <summary>What was due and nobody has seen counts for more than what is to come.</summary>
    public static BandLook Look(IEnumerable<Occurrence> dues) => dues.Select(LookOf).DefaultIfEmpty(BandLook.Seen).Max();

    public static BandLook LookOf(Occurrence due) => due.State switch
    {
        OccurrenceState.Late or OccurrenceState.Missed => BandLook.NotSeen,
        OccurrenceState.Due => BandLook.ToCome,
        _ => BandLook.Seen,
    };

    /// <summary><c>Not seen</c>, <c>1 of 2 not seen</c>, <c>Still to come</c>, or <c>Seen</c>.</summary>
    public static string Words(IReadOnlyCollection<Occurrence> dues)
    {
        var look = Look(dues);
        var count = dues.Count(d => LookOf(d) == look);
        var words = look switch { BandLook.NotSeen => "not seen", BandLook.ToCome => "still to come", _ => "seen" };
        return count == dues.Count ? char.ToUpperInvariant(words[0]) + words[1..] : string.Create(CultureInfo.InvariantCulture, $"{count} of {dues.Count} {words}");
    }

    /// <summary>What is said above the picture: how much of the plan has been seen.</summary>
    public static string Summary(PlannedFlow planned)
    {
        var dues = planned.Movements.SelectMany(m => m.Dues).ToList();
        string[] parts = [.. new[] { (BandLook.Seen, "seen"), (BandLook.NotSeen, "not seen"), (BandLook.ToCome, "still to come") }
            .Select(p => (Count: dues.Count(d => LookOf(d) == p.Item1), p.Item2)).Where(p => p.Count > 0).Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Count} {p.Item2}"))];
        return $"{dues.Count} {(dues.Count == 1 ? "payment was" : "payments were")} planned: {(parts.Length == 1 && dues.Count > 1 ? "all" + parts[0][parts[0].IndexOf(' ', StringComparison.Ordinal)..] : AccountText.List(parts))}.";
    }

    /// <summary>Under each payment: where it goes, and what was planned when that isn't what was paid.</summary>
    public static string About(FlowMovement movement, Occurrence due)
    {
        // The amount beside it is what was planned, unless something else was paid.
        var asPlanned = due.HasActualCents && Math.Abs(due.ActualCents) == Math.Abs(due.PlannedCents);
        return $"{FlowText.End(movement.From, true)} to {FlowText.End(movement.To, false)}{(asPlanned ? "" : $". Planned {MoneyText.Format(Math.Abs(due.PlannedCents))}")}";
    }

    /// <summary>The planned route as it reads for whoever is looking, so that the picture, its words and the list under it agree.</summary>
    public static GetFlowResponse For(GetFlowResponse flow, PersonClock clock)
    {
        var read = flow.Clone();
        foreach (var movement in read.Planned.Movements)
        {
            var dues = movement.Dues.Select(d => d.For(clock)).ToList();
            movement.Dues.Clear();
            movement.Dues.AddRange(dues);
        }

        return read;
    }

    /// <param name="due">As <see cref="DueText"/> reads it.</param>
    /// <param name="clock">The date of whoever is looking.</param>
    public static (string Css, string Icon, string Words) State(Occurrence due, PersonClock clock) => due.State switch
    {
        OccurrenceState.Paid => ("state--new", "check", $"Seen {due.PaidOn.ToDay().ToString("d MMM", CultureInfo.InvariantCulture)}"),
        OccurrenceState.Late => ("state--maybe", "alert", $"Not seen, {DueText.DaysLate(due.Due, due.TimeZone, clock)} late"),
        OccurrenceState.Missed => ("state--problem", "alert", "Not seen"),
        _ => ("state--seen", "history", DueText.Entered(due.EnteredOn, clock) ?? (DueText.IsToday(due.Due, due.TimeZone, clock) ? "Due today" : "Still to come")),
    };
}
