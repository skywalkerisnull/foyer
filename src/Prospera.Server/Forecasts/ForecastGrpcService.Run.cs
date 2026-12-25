using System.Globalization;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Forecasts;

/// <summary>Runs forecasts. Nothing here is stored.</summary>
public sealed partial class ForecastGrpcService
{
    private const int EventsPerPage = 200;

    public override async Task<RunForecastResponse> RunForecast(RunForecastRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var asked = await ReadAskedAsync(read, request.Years, request.ScenarioIds, request.PersonId, ct);
        read.ThrowIfInvalid();
        var (built, view) = await RunAsync(asked, ct);
        var shown = view.Accounts.Select(a => a.Id).ToHashSet();
        return new()
        {
            Start = built.Plan.Start.ToProto(),
            End = built.Plan.End.ToProto(),
            Accounts =
            {
                view.Accounts.Select(a => new ForecastAccount
                {
                    Id = a.Id.ToString(),
                    Name = a.Name,
                    Kind = built.Kinds.GetValueOrDefault(a.Id, a.Type switch { AccountType.Property => AccountKind.Property, AccountType.Vehicle => AccountKind.Vehicle, _ => AccountKind.OtherLoan }),
                    ValuedOn = built.ValuedOn.TryGetValue(a.Id, out var on) ? on.ToProto() : null,
                    ChangeId = built.Kinds.ContainsKey(a.Id) ? "" : $"{a.ChangeId}",
                }),
            },
            Points = { view.Points() },
            TaxYears = { view.TaxYears.Select(ToMessage) },
            Warnings =
            {
                view.Warnings.Select(w => new ForecastWarning
                {
                    // One the contract has no kind for yet is still shown, by its label.
                    Kind = Enum.TryParse<ForecastWarningKind>(w.Kind.ToString(), out var kind) ? kind : ForecastWarningKind.Unspecified,
                    Date = w.Date.ToProto(), AccountId = $"{w.AccountId}", Cents = w.Cents, Label = w.Label,
                }),
            },
            Gaps =
            {
                built.Gaps.Where(g => g.AccountId is not { } id || shown.Contains(id))
                    .Select(g => new ForecastGap
                    {
                        Kind = g.Kind, Name = g.Name, AccountId = $"{g.AccountId}", ItemId = $"{g.ItemId}", Message = g.Message, WeeklyCents = g.WeeklyCents,
                        HistoryFrom = g.Over?.From.ToProto(), HistoryTo = g.Over?.To.ToProto(), TransferSuggestions = g.TransferSuggestions,
                    }),
            },
            Assumptions = ToMessage(built.Assumptions),
        };
    }

    public override async Task<ListForecastEventsResponse> ListForecastEvents(ListForecastEventsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var asked = await ReadAskedAsync(read, request.Years, request.ScenarioIds, request.PersonId, ct);
        var account = read.OptionalId("account_id", request.AccountId);
        var (from, to) = (read.Day("from", request.From), read.Day("to", request.To));
        if (to < from) read.Wrong("to", "This is before the first date.");
        var after = -1;
        if (request.PageToken.Length > 0 && !int.TryParse(request.PageToken, NumberStyles.None, CultureInfo.InvariantCulture, out after)) read.Wrong("page_token", "This isn't a page of this list.");
        EventKind? only = null;
        if (request.Kind != ForecastEventKind.Unspecified)
        {
            if (Enum.TryParse<EventKind>(request.Kind.ToString(), out var kind) && Enum.IsDefined(kind)) only = kind;
            else read.Wrong("kind", "Choose a kind of event.");
        }

        read.ThrowIfInvalid();
        var (_, view) = await RunAsync(asked, ct);
        var events = view.Events.Where(e => (account is null || e.Event.AccountId == account) && (only is null || e.Event.Kind == only)
            && view.Counts(e.Event, request.Figure) && !(e.Event.Date < from) && !(e.Event.Date > to)).ToList();
        var page = events.Where(e => e.Event.Sequence > after).Take(EventsPerPage + 1).ToList();
        return new()
        {
            Events =
            {
                page.Take(EventsPerPage).Select(e => new ForecastEvent
                {
                    Sequence = e.Event.Sequence, Date = e.Event.Date.ToProto(), Kind = Enum.Parse<ForecastEventKind>(e.Event.Kind.ToString()), AccountId = e.Event.AccountId.ToString(),
                    AmountCents = e.Cents, BalanceAfterCents = e.Event.BalanceAfterCents, Label = e.Event.Label, ChangeId = $"{e.Event.ChangeId}",
                }),
            },
            NextPageToken = page.Count > EventsPerPage ? page[EventsPerPage - 1].Event.Sequence.ToString(CultureInfo.InvariantCulture) : "",
            TotalCents = events.Sum(e => e.Cents),
        };
    }

    /// <summary>Which forecast is asked for.</summary>
    private sealed record Asked(int Years, Guid? PersonId);

    private async Task<Asked> ReadAskedAsync(Fields read, int years, IReadOnlyCollection<string> scenarios, string personId, CancellationToken ct)
    {
        if (years == 0) years = await db.Assumptions.Select(a => (int?)a.Years).SingleOrDefaultAsync(ct) ?? new Data.AssumptionsEntity().Years;
        if (years is not (1 or 5 or 10 or 30)) read.Wrong("years", "Choose 1, 5, 10 or 30 years.");
        // There are no scenarios yet, so none can be found.
        if (scenarios.Count > 0) read.Wrong("scenario_ids", "One of these scenarios doesn't exist.");
        var person = read.OptionalId("person_id", personId);
        if (person is not null && !await db.People.AnyAsync(p => p.Id == person, ct)) read.Wrong("person_id", "Choose someone in the household.");
        return new(years, person);
    }

    private async Task<(BuiltPlan Built, ForecastView View)> RunAsync(Asked asked, CancellationToken ct)
    {
        var start = clock.Today();
        var last = start.AddYears(asked.Years);
        var built = await plans.BuildAsync(start, new(last.Year, last.Month, DateTime.DaysInMonth(last.Year, last.Month)), ct);
        try
        {
            return (built, new(Forecaster.Run(built.Plan), asked.PersonId));
        }
        catch (ArgumentException)
        {
            // The plan was built to be whole, so this is the engine's refusal of amounts it can't count.
            throw RpcErrors.Precondition("These amounts grow too large to forecast. Check the balances, rates and recurring amounts, or look fewer years ahead.");
        }
    }

    

    private static ForecastTaxYear ToMessage(TaxYearResult year) => new()
    {
        PersonId = year.PersonId.ToString(),
        EndsIn = year.EndsIn,
        Lines = { year.Lines.Select(l => new ForecastTaxLine { Kind = Enum.Parse<ForecastTaxLineKind>(l.Kind.ToString()), Cents = l.Cents, Label = l.Label }) },
        TaxableCents = year.Assessment.TaxableCents,
        Components = { year.Assessment.Components.Select(c => new ForecastTaxComponent { Name = c.Name, Cents = c.Cents }) },
        PayableCents = year.Assessment.PayableCents,
        WithheldCents = year.WithheldCents,
        SettledCents = year.SettledCents,
        SettledOn = year.SettledOn.ToProto(),
        PartEstimated = year.PartEstimated,
        Assumed = year.Assumed,
    };
}
