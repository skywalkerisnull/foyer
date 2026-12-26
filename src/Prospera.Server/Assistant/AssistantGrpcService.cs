using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Assistant;

/// <summary>Whether AI assistants may read, and what they asked for (ADR-0004). For people only: no method here is open to an assistant.</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class AssistantGrpcService(
    ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, TimeProvider clock, HouseholdClock household, IOptions<ProsperaAuthOptions> auth) : AssistantService.AssistantServiceBase
{
    private const int CallsMost = 50;

    public override async Task<GetAssistantAccessResponse> GetAssistantAccess(GetAssistantAccessRequest request, ServerCallContext context) =>
        new() { Access = await ReadAsync(context.CancellationToken) };

    public override async Task<AllowAssistantResponse> AllowAssistant(AllowAssistantRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (!auth.Value.HasAssistant) throw RpcErrors.Precondition("This Prospera isn't set up for AI assistants.");
        var me = await current.RequireAsync(ct);
        var now = clock.GetUtcNow();
        var agreement = await db.AssistantAgreements.SingleOrDefaultAsync(a => a.PersonId == me.Id, ct);
        var before = agreement?.EndsAt;
        if (agreement is null) db.AssistantAgreements.Add(agreement = new() { PersonId = me.Id });
        (agreement.AgreedAt, agreement.EndsAt) = (now, now + AssistantAgreementEntity.Lasts);
        changes.Record(RecordTypes.Assistant, me.Id, "allowed", [new("until_date", before is { } was ? Day(was) : null, Day(agreement.EndsAt))]);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (RpcErrors.IsDuplicate(ex))
        {
            // A double click: the other one agreed.
        }

        return new() { Access = await ReadAsync(ct) };
    }

    public override async Task<StopAssistantResponse> StopAssistant(StopAssistantRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var me = await current.RequireAsync(ct);
        if (await db.AssistantAgreements.SingleOrDefaultAsync(a => a.PersonId == me.Id, ct) is { } agreement)
        {
            db.AssistantAgreements.Remove(agreement);
            changes.Record(RecordTypes.Assistant, me.Id, "stopped", [new("until_date", Day(agreement.EndsAt), null)]);
            await db.SaveChangesAsync(ct);
        }

        return new() { Access = await ReadAsync(ct) };
    }

    public override async Task<ListAssistantCallsResponse> ListAssistantCalls(ListAssistantCallsRequest request, ServerCallContext context)
    {
        var since = clock.GetUtcNow() - AssistantCallEntity.KeptFor;
        var calls = await db.AssistantCalls.AsNoTracking().Where(c => c.At > since).OrderByDescending(c => c.Id).Take(CallsMost).ToListAsync(context.CancellationToken);
        return new()
        {
            Calls =
            {
                calls.Select(c => new AssistantCall
                {
                    At = c.At.ToTimestamp(), PersonName = c.PersonName, Tool = c.Tool, From = c.From.ToProto(), To = c.To.ToProto(), Rows = c.Rows, Refused = c.Refused,
                }),
            },
        };
    }

    private async Task<AssistantAccess> ReadAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var agreements = await db.AgreementsAsync(ct);
        return new()
        {
            Available = auth.Value.HasAssistant,
            On = auth.Value.HasAssistant && agreements.Allow(now),
            People =
            {
                agreements.Select(a => new AssistantAgreement
                {
                    PersonId = a.PersonId.ToString(), DisplayName = a.Name, Agreed = a.Holds(now), Until = a.EndsAt is { } ends ? Local(ends).ToProto() : null,
                }),
            },
        };
    }

    private DateOnly Local(DateTimeOffset moment) => DateOnly.FromDateTime(household.Local(moment));

    private string? Day(DateTimeOffset moment) => RecordedField.Date("until_date", Local(moment)).Value;
}
