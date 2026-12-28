using System.Globalization;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Changes;

/// <summary>Reads the change record, which <see cref="ChangeRecorder"/> writes.</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class ChangeGrpcService(ProsperaDbContext db, ISettings settings) : ChangeService.ChangeServiceBase
{
    public override async Task<ListChangesResponse> ListChanges(ListChangesRequest request, ServerCallContext context)
    {
        var pageSize = settings.Get(ProsperaSettings.ChangesPage);
        var query = db.Changes.AsNoTracking();
        if (request.RecordId.Length > 0)
        {
            var recordId = RpcErrors.ParseId("record_id", request.RecordId);
            query = query.Where(c => c.RecordId == recordId);
        }

        if (request.PageToken.Length > 0)
        {
            if (!long.TryParse(request.PageToken, NumberStyles.None, CultureInfo.InvariantCulture, out var after))
            {
                throw RpcErrors.Invalid("page_token", "This page doesn't exist. Start from the first one.");
            }

            query = query.Where(c => c.Id < after);
        }

        // One more than a page, to know whether there is another.
        var changes = await query.OrderByDescending(c => c.Id).Take(pageSize + 1)
            .Include(c => c.Fields.OrderBy(f => f.Position)).ToListAsync(context.CancellationToken);
        var page = changes.Take(pageSize).ToList();
        return new()
        {
            Changes = { page.Select(ToMessage) },
            NextPageToken = changes.Count > pageSize ? page[^1].Id.ToString(CultureInfo.InvariantCulture) : "",
        };
    }

    private static Change ToMessage(ChangeEntity change)
    {
        var message = new Change
        {
            Id = change.Id.ToString(CultureInfo.InvariantCulture),
            At = change.At.ToTimestamp(),
            PersonId = change.PersonId?.ToString() ?? "",
            PersonName = change.PersonName,
            RecordType = change.RecordType,
            RecordId = change.RecordId.ToString(),
            Action = change.Action,
        };
        foreach (var field in change.Fields)
        {
            var changed = new ChangedField { Field = field.Field };
            if (field.Old is not null) changed.OldValue = field.Old;
            if (field.New is not null) changed.NewValue = field.New;
            message.Fields.Add(changed);
        }

        return message;
    }
}
