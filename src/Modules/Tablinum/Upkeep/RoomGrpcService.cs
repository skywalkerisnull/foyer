using System.Globalization;
using System.Security.Claims;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Tablinum.Contracts.Upkeep.V1;
using Tablinum.Data;
using Tablinum.Infrastructure;

namespace Tablinum.Upkeep;

/// <summary>Each change holds the room's thing to itself first, so none waits for a round, a finish or an undo that holds something it needs.</summary>
[Authorize(Policy = Policies.Member)]
public sealed class RoomGrpcService(TablinumDbContext db, IPeople home, HomeClock clock, UpkeepGrpcService upkeep, INotifier notifier) : RoomService.RoomServiceBase
{
    public override async Task<ListRoomsResponse> ListRooms(ListRoomsRequest request, ServerCallContext context)
    {
        var check = new Checks();
        var thing = check.Id("thingId", request.ThingId, "There's no such thing.");
        check.Done();
        return new ListRoomsResponse { Rooms = { await RoomsAsync(db.Rooms.Where(r => thing == null || r.ThingId == thing), context.CancellationToken) } };
    }

    [Authorize(Policy = TablinumPermissions.Things)]
    public override async Task<AddRoomsResponse> AddRooms(AddRoomsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = Checks.Known(request.ThingId, "Thing");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await HoldAsync(id, ct);
        var check = new Checks();
        var names = request.Names.Select(n => check.Text("names", n, 60)).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count == 0) check.Wrong("names", "Enter a room.");
        if (names.Count > 40) check.Wrong("names", "Use 40 rooms or fewer.");
        var count = check.Number("batteryCount", request.BatteryCount, 0, 20);
        var battery = await BatteryAsync(request.BatteryId, request.BatteryName, request.BatterySize, check, ct);
        check.Done();
        var there = await db.Rooms.AsNoTracking().Where(r => r.ThingId == id).ToListAsync(ct);
        var next = there.Select(r => r.Position + 1).DefaultIfEmpty().Max();
        // Sent twice, the second finds them there.
        foreach (var name in names.Where(n => !there.Any(r => Same(r.Name, n)))) db.Rooms.Add(new RoomEntity { Id = Guid.CreateVersion7(), ThingId = id, Name = name, BatteryId = battery, BatteryCount = count, Position = next++ });
        await db.SaveChangesAsync(ct);
        var answer = new AddRoomsResponse { Rooms = { await RoomsAsync(db.Rooms.Where(r => r.ThingId == id), ct) } };
        await transaction.CommitAsync(ct);
        return answer;
    }

    [Authorize(Policy = TablinumPermissions.Things)]
    public override async Task<UpdateRoomResponse> UpdateRoom(UpdateRoomRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var said = request.Room ?? new Room();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var room = await LockAsync(said.Id, ct);
        Checks.Unchanged(said.Revision, room.Revision);
        var check = new Checks();
        var name = check.Text("name", said.Name, 60, "Enter a room.");
        if ((await db.Rooms.Where(r => r.ThingId == room.ThingId && r.Id != room.Id).Select(r => r.Name).ToListAsync(ct)).Any(n => Same(n, name))) check.Wrong("name", "It already has a room called that.");
        var changed = check.Date("batteryChanged", said.BatteryChanged);
        if (changed > clock.Today) check.Wrong("batteryChanged", "That day hasn't come yet.");
        (room.Note, room.BatteryCount) = (check.Text("note", said.Note, 200), check.Number("batteryCount", said.BatteryCount, 0, 20));
        room.BatteryId = await BatteryAsync(said.BatteryId, said.BatteryName, said.BatterySize, check, ct);
        check.Done();
        // What one room made is known by its name.
        if (room.Name != name) await db.Jobs.Where(j => j.RoomId == room.Id && j.NextDue != null).ExecuteUpdateAsync(j => j.SetProperty(x => x.Place, name), ct);
        room.Name = name;
        room.Revision++;
        if (changed is { } on && !await db.BatteryChanges.AnyAsync(c => c.RoomId == room.Id && c.On == on, ct)) db.BatteryChanges.Add(new BatteryChangeEntity { Id = Guid.CreateVersion7(), RoomId = room.Id, On = on, RecordedAt = clock.Now });
        await db.SaveChangesAsync(ct);
        var answer = new UpdateRoomResponse { Room = (await RoomsAsync(db.Rooms.Where(r => r.Id == room.Id), ct)).Single() };
        await transaction.CommitAsync(ct);
        return answer;
    }

    [Authorize(Policy = TablinumPermissions.Things)]
    public override async Task<DeleteRoomResponse> DeleteRoom(DeleteRoomRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var room = await LockAsync(request.Id, ct);
        // There's no battery there to change any more. Anything else it needed is still to be done.
        var gone = await db.Jobs.Where(j => j.RoomId == room.Id && j.ForBattery && j.NextDue != null).ToListAsync(ct);
        db.Jobs.RemoveRange(gone);
        db.Rooms.Remove(room);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        foreach (var job in gone) await notifier.WithdrawAsync(TablinumModule.Id, Reminders.About(job.Id.ToString()), ct: CancellationToken.None);
        return new DeleteRoomResponse();
    }

    [Authorize(Policy = TablinumPermissions.Done)]
    public override async Task<ReportLowBatteryResponse> ReportLowBattery(ReportLowBatteryRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var room = await LockAsync(request.Id, ct);
        var check = new Checks();
        var person = check.Id("personId", request.PersonId, "Choose somebody in the household.");
        if (person is { } who && (await home.AllAsync(ct)).Find(who) is null) check.Wrong("personId", "Choose somebody in the household.");
        if (room.BatteryCount == 0) check.Wrong("id", "That room has no battery.");
        check.Done();
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.RoomId == room.Id && j.ForBattery && j.NextDue != null, ct);
        if (job is null)
        {
            job = new JobEntity
            {
                Id = Guid.CreateVersion7(), ThingId = room.ThingId, RoomId = room.Id, Place = room.Name, ForBattery = true, Name = "Change the battery", Once = true, NextDue = clock.Today, DueBy = DueBy.Person, PersonId = person, CreatedAt = clock.Now, UpdatedAt = clock.Now,
            };
            if (room.BatteryId is { } battery) job.Uses.Add(new JobUseEntity { ConsumableId = battery, Amount = room.BatteryCount });
            db.Jobs.Add(job);
            await db.SaveChangesAsync(ct);
        }

        var answer = new ReportLowBatteryResponse { Job = await upkeep.OneAsync(job.Id, context) };
        await transaction.CommitAsync(ct);
        return answer;
    }

    public override async Task<ListBatteryChangesResponse> ListBatteryChanges(ListBatteryChangesRequest request, ServerCallContext context)
    {
        var check = new Checks();
        var (thing, room) = (check.Id("thingId", request.ThingId, "There's no such thing."), check.Id("roomId", request.RoomId, "There's no such room."));
        if (thing is null && room is null) check.Wrong("thingId", "Say which thing, or which room.");
        check.Done();
        var all = await db.BatteryChanges.AsNoTracking().Include(c => c.Room).ThenInclude(r => r.Thing).Where(c => (thing == null || c.Room.ThingId == thing) && (room == null || c.RoomId == room)).ToListAsync(context.CancellationToken);
        return new ListBatteryChangesResponse
        {
            Changes =
            {
                from its in all.GroupBy(c => c.RoomId)
                let days = its.OrderBy(c => c.On).ThenBy(c => c.RecordedAt).ToList()
                from at in Enumerable.Range(0, days.Count)
                let now = days[at]
                let was = at > 0 ? days[at - 1].On : (DateOnly?)null
                orderby now.On descending, now.Room.Position
                select new BatteryChange
                {
                    Id = now.Id.ToString(), RoomId = now.RoomId.ToString(), RoomName = now.Room.Name, ThingName = now.Room.Thing.Name, On = now.On.Iso(), Since = was.Iso(), LastedDays = was is { } before ? now.On.DayNumber - before.DayNumber : 0,
                },
            },
        };
    }

    private static bool Same(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    private async Task HoldAsync(Guid thing, CancellationToken ct)
    {
        if (await db.Things.Where(t => t.Id == thing).ForUpdate().Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct) is null) throw Checks.NotFound("Thing");
    }

    private async Task<RoomEntity> LockAsync(string said, CancellationToken ct)
    {
        var id = Checks.Known(said, "Room");
        await HoldAsync(await db.Rooms.Where(r => r.Id == id).Select(r => (Guid?)r.ThingId).FirstOrDefaultAsync(ct) ?? throw Checks.NotFound("Room"), ct);
        return await db.Rooms.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw Checks.NotFound("Room");
    }

    /// <summary>The battery that's meant, added to the consumables when it's one nobody has named yet.</summary>
    private async Task<Guid?> BatteryAsync(string id, string name, string size, Checks check, CancellationToken ct)
    {
        if (id.Length == 0 && name.Trim().Length == 0) return null;
        // Held, so none goes before the room is saved.
        var all = await db.Consumables.OrderBy(c => c.Id).ForKeyShare().AsNoTracking().ToListAsync(ct);
        if (id.Length > 0)
        {
            if (Guid.TryParse(id, out var known) && all.Any(c => c.Id == known)) return known;
            check.Wrong("batteryId", "Choose one of the consumables.");
            return null;
        }

        (name, size) = (check.Text("batteryName", name, 80), check.Text("batterySize", size, 80));
        var key = $"{name}\n{size}".ToLowerInvariant();
        if (all.FirstOrDefault(c => c.NameKey == key) is { } there) return there.Id;
        var one = new ConsumableEntity { Id = Guid.CreateVersion7(), Name = name, Size = size, NameKey = key };
        db.Consumables.Add(one);
        return one.Id;
    }

    private async Task<IReadOnlyList<Room>> RoomsAsync(IQueryable<RoomEntity> which, CancellationToken ct)
    {
        var rooms = await which.AsNoTracking().Include(r => r.Thing).Include(r => r.Battery).Include(r => r.Changes).AsSplitQuery().ToListAsync(ct);
        var ids = rooms.Select(r => r.Id).ToList();
        var low = (await db.Jobs.AsNoTracking().Where(j => j.ForBattery && j.NextDue != null && j.RoomId != null && ids.Contains(j.RoomId.Value)).Select(j => new { j.Id, Room = j.RoomId!.Value }).ToListAsync(ct)).ToLookup(j => j.Room, j => j.Id);
        return
        [
            .. rooms.OrderBy(r => r.Thing.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.ThingId).ThenBy(r => r.Position).ThenBy(r => r.Id).Select(r => new Room
            {
                Id = r.Id.ToString(), ThingId = r.ThingId.ToString(), ThingName = r.Thing.Name, Name = r.Name, Note = r.Note, BatteryId = r.BatteryId?.ToString() ?? "", BatteryName = r.Battery?.Name ?? "", BatterySize = r.Battery?.Size ?? "", BatteryCount = r.BatteryCount,
                BatteryChanged = r.Changes.Select(c => (DateOnly?)c.On).Max().Iso(), LowJobId = low[r.Id].Select(j => j.ToString()).FirstOrDefault() ?? "", Revision = r.Revision.ToString(CultureInfo.InvariantCulture),
            }),
        ];
    }
}
