using System.Globalization;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Forecasts;

/// <summary>Runs forecasts. Nothing here is stored: a run is only held in memory until something changes.</summary>
public sealed partial class ForecastGrpcService
{
    private const int EventsPerPage = 200;

    [OnlyReads("Works it out, and keeps nothing.")]
    public override async Task<RunForecastResponse> RunForecast(RunForecastRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var asked = await ReadAskedAsync(read, request.Years, request.ScenarioIds, request.PersonId, ct);
        if (request.ByPerson && asked.PersonId is not null) read.Wrong("by_person", "One person's share can't be divided between people.");
        read.ThrowIfInvalid();
        return await RememberAsync(("run", asked.Years, string.Join(',', asked.Scenarios), asked.PersonId, request.ByPerson), asked, run => ForecastRunner.ToMessage(run, asked.PersonId, request.ByPerson), context);
    }

    public override async Task<ListForecastEventsResponse> ListForecastEvents(ListForecastEventsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var asked = await ReadAskedAsync(read, request.Years, request.ScenarioIds, request.PersonId, ct);
        var account = read.OptionalId("account_id", request.AccountId);
        var taxOf = read.OptionalId("tax_person_id", request.TaxPersonId);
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
        return await RememberAsync(request.Clone(), asked, EventsOf, context);

        ListForecastEventsResponse EventsOf(Ran run)
        {
            var view = new ForecastView(run.Result, asked.PersonId);
            var events = view.Events.Where(e => (account is null || e.Event.AccountId == account) && (only is null || e.Event.Kind == only) && (taxOf is null || (e.Event.Source == SourceKind.TaxYear && e.Event.SourceId == taxOf))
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
    }

    /// <summary>What is shown of a run, from the server's memory when nothing has changed since. It is shared, so it must not be changed.</summary>
    private Task<T> RememberAsync<T>(object question, Asked asked, Func<Ran, T> show, ServerCallContext call) where T : class, IMessage => memory.AskAsync<T>(db, question, async (services, stopping) =>
    {
        var ready = await services.GetRequiredService<ForecastRunner>().ReadAsync(asked.Years, [asked.Scenarios], stopping);
        return () => sides.RunAsync(() => show(ForecastRunner.Run(ready, 0)));
    }, shown => shown.CalculateSize() * HouseholdMemory.BytesEach, call);

    /// <summary>Which forecast is asked for.</summary>
    private sealed record Asked(int Years, IReadOnlyList<Guid> Scenarios, Guid? PersonId);

    private async Task<Asked> ReadAskedAsync(Fields read, int years, IReadOnlyList<string> scenarios, string personId, CancellationToken ct)
    {
        years = await runner.ReadYearsAsync(read, years, ct);
        var ids = await runner.ReadScenariosAsync(read, "scenario_ids", scenarios, ct);
        var person = read.OptionalId("person_id", personId);
        if (person is not null && !await db.People.AnyAsync(p => p.Id == person, ct)) read.Wrong("person_id", "Choose someone in the household.");
        return new(years, ids, person);
    }
}
