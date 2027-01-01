using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Recurring;

/// <summary>Which categories of bills are on a person's own calendar. It changes no record, so whoever may look may choose, and no change is written down.</summary>
public sealed partial class RecurringGrpcService
{
    public override async Task<ListCalendarCategoriesResponse> ListCalendarCategories(ListCalendarCategoriesRequest request, ServerCallContext context)
    {
        var (today, ct) = (clock.Today(), context.CancellationToken);
        var hidden = await HiddenAsync((await current.RequireAsync(ct)).Id, ct);
        var used = (await db.RecurringItems.Where(i => i.Kind == RecurringKind.Bill && i.CategoryId != null && (i.LastDue == null || i.LastDue >= today)).Select(i => i.CategoryId!.Value).Distinct().ToListAsync(ct)).Union(hidden).ToList();
        var categories = await db.Categories.AsNoTracking().Where(c => used.Contains(c.Id)).ToListAsync(ct);
        return new()
        {
            Categories =
            {
                categories.OrderBy(c => c.Group, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Id)
                    .Select(c => new CalendarCategory { CategoryId = c.Id.ToString(), Name = c.Name, Group = c.Group, Hidden = hidden.Contains(c.Id) }),
            },
        };
    }

    public override async Task<SetCalendarCategoriesResponse> SetCalendarCategories(SetCalendarCategoriesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var show = request.ShowCategoryIds.Select(id => RpcErrors.ParseId("show_category_ids", id)).ToHashSet();
        var hide = request.HideCategoryIds.Select(id => RpcErrors.ParseId("hide_category_ids", id)).ToHashSet();
        if (show.Overlaps(hide)) throw RpcErrors.Invalid("hide_category_ids", "Show a category or hide it, not both.");
        var me = (await current.RequireAsync(ct)).Id;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (show.Count > 0) await db.CalendarHiddenCategories.Where(h => h.PersonId == me && show.Contains(h.CategoryId)).ExecuteDeleteAsync(ct);
        // Held, so none is deleted between here and the save.
        var there = await db.Categories.Where(c => hide.Contains(c.Id)).ForKeyShare().Select(c => c.Id).ToListAsync(ct);
        if (there.Count > 0) await db.InsertAllMissingAsync(there.Select(id => new Data.CalendarHiddenCategoryEntity { PersonId = me, CategoryId = id }), ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    private async Task<HashSet<Guid>> HiddenAsync(Guid person, CancellationToken ct) =>
        [.. await db.CalendarHiddenCategories.Where(h => h.PersonId == person).Select(h => h.CategoryId).ToListAsync(ct)];
}
