using System.Globalization;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using AssistantCall = Prospera.Contracts.V1.AssistantCall;

namespace Prospera.Server.Assistant;

/// <summary>Whether AI assistants are let in, and what they asked for (ADR-0004). For people only, but for the one that writes an assistant's calls down.</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class AssistantGrpcService(
    ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, TimeProvider clock, HouseholdClock household, IOptions<AssistantOptions> options, ISettings settings) : AssistantService.AssistantServiceBase
{
    private const int PageSize = 50;
    /// <summary>In the change record: what they agreed that assistants may change. Not there in agreements from when they only read.</summary>
    public const string MayChange = "may_change";

    public override async Task<GetAssistantAccessResponse> GetAssistantAccess(GetAssistantAccessRequest request, ServerCallContext context) =>
        new() { Access = await ReadAsync(context.CancellationToken) };

    [Fresh(FreshFor.Assistant)]
    public override async Task<AllowAssistantResponse> AllowAssistant(AllowAssistantRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (!options.Value.Offered) throw RpcErrors.Precondition("This Prospera isn't set up for AI assistants.");
        var days = settings.Get(ProsperaSettings.AgreementLasts);
        // They read another number, and agree only to what they read.
        if (request.Days != 0 && request.Days != days) throw RpcErrors.Stale();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.LockPeopleAsync(ct);
        // Read once the rows are held: someone unlinked a moment ago has no say any more.
        var me = await current.RequireAsync(ct);
        var now = clock.GetUtcNow();
        var agreement = await db.AssistantAgreements.SingleOrDefaultAsync(a => a.PersonId == me.Id, ct);
        var before = agreement?.EndsAt;
        if (agreement is null) db.AssistantAgreements.Add(agreement = new() { PersonId = me.Id });
        (agreement.AgreedAt, agreement.EndsAt) = (now, now.AddDays(days));
        changes.Record(RecordTypes.Assistant, me.Id, "allowed", [new("until_date", before is { } was ? Day(was) : null, Day(agreement.EndsAt)), new(MayChange, null, "Categories and rules")]);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Access = await ReadAsync(ct) };
    }

    public override async Task<StopAssistantResponse> StopAssistant(StopAssistantRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.LockPeopleAsync(ct);
        var me = await current.RequireAsync(ct);
        if (await db.AssistantAgreements.SingleOrDefaultAsync(a => a.PersonId == me.Id, ct) is { } agreement)
        {
            db.AssistantAgreements.Remove(agreement);
            changes.Record(RecordTypes.Assistant, me.Id, "stopped", [new("until_date", Day(agreement.EndsAt), null)]);
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return new() { Access = await ReadAsync(ct) };
    }

    public override async Task<ListAssistantCallsResponse> ListAssistantCalls(ListAssistantCallsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var since = clock.GetUtcNow().AddDays(-settings.Get(ProsperaSettings.CallsKept));
        var after = long.MaxValue;
        if (request.PageToken.Length > 0 && !long.TryParse(request.PageToken, NumberStyles.None, CultureInfo.InvariantCulture, out after))
            throw RpcErrors.Invalid("page_token", "This page doesn't exist. Start from the first one.");

        var kept = db.AssistantCalls.AsNoTracking().Where(c => c.At > since);
        // One more than a page, to know whether there is another.
        var calls = await kept.Where(c => c.Id < after).OrderByDescending(c => c.Id).Take(PageSize + 1).ToListAsync(ct);
        var page = calls.Take(PageSize).ToList();
        var zone = household.ZoneId;
        var days = await kept.GroupBy(c => new { Day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(c.At.UtcDateTime, zone)), c.Tool })
            .Select(g => new { g.Key.Day, g.Key.Tool, Calls = g.Count(), Refused = g.Count(c => c.Refused) }).ToListAsync(ct);
        return new()
        {
            Calls =
            {
                page.Select(c => new AssistantCall
                {
                    At = c.At.ToTimestamp(), PersonName = c.PersonName, Tool = c.Tool, From = c.From.ToProto(), To = c.To.ToProto(), Rows = c.Rows, Refused = c.Refused,
                }),
            },
            NextPageToken = calls.Count > PageSize ? page[^1].Id.ToString(CultureInfo.InvariantCulture) : "",
            Days =
            {
                days.OrderByDescending(d => d.Day).ThenByDescending(d => d.Calls).ThenBy(d => d.Tool, StringComparer.Ordinal)
                    .Select(d => new AssistantCallCount { Day = d.Day.ToProto(), Tool = d.Tool, Calls = d.Calls, Refused = d.Refused }),
            },
        };
    }

    [AssistantRecords]
    public override async Task<RecordAssistantCallResponse> RecordAssistantCall(RecordAssistantCallRequest request, ServerCallContext context)
    {
        // Also when the assistant has stopped waiting.
        var ct = CancellationToken.None;
        if (!current.IsAssistant) throw RpcErrors.PermissionDenied("Only an assistant's calls are written down.");
        if (Mcp.McpSetup.Find(request.Tool) is null) throw RpcErrors.Invalid("tool", "There is no such tool.");
        var read = new Fields();
        var (from, to) = (read.Day("from", request.From), read.Day("to", request.To));
        read.ThrowIfInvalid();
        var person = await current.GetAsync(ct);
        var now = clock.GetUtcNow();
        var agreements = await db.AgreementsAsync(ct);
        var sight = options.Value.Offered ? agreements.SightOf(person?.Id, now) : null;
        var verdict = person is null ? AssistantVerdict.NotLinked
            : request.Changed ? AssistantVerdict.Give
            : sight is null ? AssistantVerdict.NotAgreed
            : !request.Refused && !(request.Seen.Count == 1 && request.Seen[0] == $"{sight}") ? AssistantVerdict.Changed : AssistantVerdict.Give;
        var refused = request.Refused || verdict != AssistantVerdict.Give;
        db.AssistantCalls.Add(new()
        {
            At = now, PersonId = person?.Id, PersonName = person?.DisplayName ?? "", Tool = request.Tool,
            From = from, To = to, Rows = refused ? 0 : request.Rows, Refused = refused,
        });
        await db.SaveChangesAsync(ct);
        var leftOut = verdict == AssistantVerdict.Give && sight is not null ? agreements.Where(a => !sight.People.Contains(a.PersonId)).Select(a => a.Name) : [];
        return new() { Verdict = verdict, LeftOut = { leftOut } };
    }

    private async Task<AssistantAccess> ReadAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (agreements, me) = (await db.AgreementsAsync(ct), await current.GetAsync(ct));
        return new()
        {
            Available = options.Value.Offered,
            On = options.Value.Offered && agreements.SightOf(me?.Id, now) is not null,
            People =
            {
                agreements.Select(a => new AssistantAgreement
                {
                    PersonId = a.PersonId.ToString(), DisplayName = a.Name, Agreed = a.Holds(now), SignsIn = a.SignsIn, Until = a.EndsAt is { } ends ? Local(ends).ToProto() : null,
                }),
            },
        };
    }

    private DateOnly Local(DateTimeOffset moment) => DateOnly.FromDateTime(household.Local(moment));

    private string? Day(DateTimeOffset moment) => RecordedField.Date("until_date", Local(moment)).Value;
}
