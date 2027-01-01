using System.Globalization;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models;
using Feeding.Module.Auth;
using Feeding.Services;
using Feeding.Services.Ui;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Baby = Feeding.Contracts.V1.Baby;
using BabyRow = Feeding.Models.Baby;

namespace Feeding.Module.Api;

/// <summary>The children. Which one GetBaby and UpdateBaby are about is settled as for any other call; the rest are about them all.</summary>
[Authorize(Policy = Policies.Member), NoFeature("Who they are is always there.")]
internal sealed class BabyGrpcService(Records records, Turns turns, IDbContextFactory<FeedingContext> contexts, IRealTimeService changes) : BabyService.BabyServiceBase
{
    private const string What = "Child", OneAtATime = "babies";

    public override async Task<GetBabyResponse> GetBaby(GetBabyRequest request, ServerCallContext context) => new() { Baby = await OneAsync(WhoseRecords.Baby, context.CancellationToken) };

    public override async Task<ListBabiesResponse> ListBabies(ListBabiesRequest request, ServerCallContext context)
    {
        await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
        var rows = await db.Babies.AsNoTracking().IgnoreQueryFilters([FeedingContext.Deleted]).Where(b => request.ShowDeleted || !b.IsDeleted).OrderBy(b => b.SortOrder).ThenBy(b => b.Id).ToListAsync(context.CancellationToken);
        var lost = await LostAsync(db, context.CancellationToken);
        var colours = await ColoursAsync(db, context.CancellationToken);
        return new() { Babies = { rows.Select(b => ToContract(b, lost, colours)) } };
    }

    [Authorize(Policy = FeedingPolicies.Baby)]
    public override async Task<UpdateBabyResponse> UpdateBaby(UpdateBabyRequest request, ServerCallContext context)
    {
        var (sent, id, ct) = (request.Baby ?? new(), WhoseRecords.Baby, context.CancellationToken);
        var problems = new Problems();
        problems.Unless(sent.Id == 0 || sent.Id == id, "id", "These are another child's details.");
        problems.ThrowIfAny();
        await turns.TakeAsync(OneAtATime, () => records.ChangeAsync<BabyRow>(id, What, Any, async (db, row) =>
        {
            // Null until the first change, which has nothing to go by.
            if (row.UpdatedAt != sent.UpdateTime?.ToDateTime()) throw Problems.Changed();
            // Only a name that's new: two who had one before this was asked can still have the rest changed.
            if (Key(sent.Name) != Key(row.Name)) await NotAnothersAsync(db, sent.Name, id, ct);
            Apply(row, sent);
            if (sent.HasPutAway && sent.PutAway && !row.PutAway) await NotTheOnlyOneAsync(db, id, ct);
            if (sent.HasPutAway) row.PutAway = sent.PutAway;
            if (sent.HasSortOrder) row.SortOrder = sent.SortOrder;
            if (sent.HasColour && sent.Colour.Length > 0)
            {
                // Everyone else keeps what they've been seen with, so one chosen that another has stays theirs too, and both are told.
                var seen = await ColoursAsync(db, ct);
                foreach (var other in await db.Babies.Where(b => b.Id != id && b.Colour == null).ToListAsync(ct)) other.Colour = seen.GetValueOrDefault(other.Id);
                row.Colour = sent.Colour;
            }

            if (sent.HasUsualMilkFoodId) row.UsualMilkFoodId = sent.UsualMilkFoodId > 0 ? sent.UsualMilkFoodId : null;
            // Typed in again. What couldn't be read is kept all the same.
            if (row.BirthDate is not null && await LostAsync(db, ct) == id) (await db.AppSettings.SingleAsync(s => s.Key == Children.Unread, ct)).Key = "BabyProfile.unread";
            return true;
        }, ct), ct);
        return new() { Baby = await OneAsync(id, ct) };
    }

    [Authorize(Policy = FeedingPolicies.Baby)]
    public override async Task<CreateBabyResponse> CreateBaby(CreateBabyRequest request, ServerCallContext context)
    {
        var (sent, ct) = (request.Baby ?? new(), context.CancellationToken);
        var problems = new Problems();
        // Always one: a file says who they are by it.
        var clientId = problems.ClientId(sent.ClientId) ?? Guid.NewGuid();
        problems.Unless(sent.Name.Trim().Length > 0, "name", "Enter a name.");
        problems.Unless(!sent.PutAway, "put_away", "Add them first.");
        problems.ThrowIfAny();
        var made = await turns.TakeAsync(OneAtATime, () => records.MakeOnceAsync(clientId, What, Any, async () =>
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            await NotAnothersAsync(db, sent.Name, 0, ct);
            var row = new BabyRow { ClientId = clientId, CreatedAt = records.Now, SortOrder = sent.HasSortOrder ? sent.SortOrder : (await db.Babies.MaxAsync(b => (int?)b.SortOrder, ct) ?? 0) + 10 };
            Apply(row, sent);
            row.UsualMilkFoodId = sent.UsualMilkFoodId > 0 ? sent.UsualMilkFoodId : null;
            row.Colour = sent.Colour.Length > 0 ? sent.Colour : ChildColours.Next((await ColoursAsync(db, ct)).Values);
            db.Add(row);
            await db.SaveChangesAsync(ct);
            await changes.NotifyDataChanged();
            return row;
        }, ct), ct);
        return new() { Baby = await OneAsync(made.Id, ct) };
    }

    [Authorize(Policy = FeedingPolicies.Baby)]
    public override async Task<DeleteBabyResponse> DeleteBaby(DeleteBabyRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await turns.TakeAsync(OneAtATime, () => records.ChangeAsync<BabyRow>(request.Id, What, Any, async (db, row) =>
        {
            await NotTheOnlyOneAsync(db, row.Id, ct);
            using (WhoseRecords.Everyone())
            {
                // Which medicines they were said to have isn't something that happened, and is there again if they're restored.
                foreach (var kind in db.Model.GetEntityTypes().Where(e => e.BaseType is null && e.ClrType.IsAssignableTo(typeof(IOfABaby)) && e.ClrType != typeof(Models.Medications.MedicineForBaby)))
                {
                    if (await (Task<bool>)Has.MakeGenericMethod(kind.ClrType).Invoke(null, [db, row.Id, ct])!) throw Problems.NotNow("There are records of this child, and they'd be lost from sight. Put them away instead.");
                }
            }

            (row.IsDeleted, row.DeletedAt) = (true, records.Now);
            return true;
        }, ct), ct);
        return new();
    }

    [Authorize(Policy = FeedingPolicies.Baby)]
    public override async Task<RestoreBabyResponse> RestoreBaby(RestoreBabyRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await turns.TakeAsync(OneAtATime, () => records.ChangeAsync<BabyRow>(request.Id, What, Any, async (db, row) =>
        {
            if (!row.IsDeleted) return false;
            if (await CalledAsync(db, row.Name, row.Id, ct) is { } other) throw Problems.NotNow($"There's a child called {other} now. Change that name first.");
            (row.IsDeleted, row.DeletedAt) = (false, null);
            return true;
        }, ct, evenDeleted: true), ct);
        return new() { Baby = await OneAsync(request.Id, context.CancellationToken) };
    }

    private static readonly System.Reflection.MethodInfo Has = typeof(BabyGrpcService).GetMethod(nameof(HasAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
    /// <summary>Deleted ones too: they can be restored.</summary>
    private static Task<bool> HasAsync<T>(FeedingContext db, int baby, CancellationToken ct) where T : class, IOfABaby => db.Set<T>().IgnoreQueryFilters([FeedingContext.Deleted]).AnyAsync(r => r.BabyId == baby, ct);

    private static bool Any(BabyRow _) => true;

    private static string Key(string name) => MedicineNames.Key(name);

    /// <summary>What another child is called, if it's this. The name is all that tells them apart on a form.</summary>
    private static async Task<string?> CalledAsync(FeedingContext db, string name, int but, CancellationToken ct) =>
        Key(name) is { Length: > 0 } key ? (await db.Babies.Where(b => b.Id != but).Select(b => b.Name).ToListAsync(ct)).FirstOrDefault(n => Key(n) == key) : null;

    private static async Task NotAnothersAsync(FeedingContext db, string name, int but, CancellationToken ct)
    {
        var problems = new Problems();
        if (await CalledAsync(db, name, but, ct) is { } other) problems.Add("name", $"There's already a child called {other}. Use a name that tells them apart.");
        problems.ThrowIfAny();
    }

    /// <summary>There's always one that isn't put away: it's whom a page that's asked for no child shows.</summary>
    private static async Task NotTheOnlyOneAsync(FeedingContext db, int id, CancellationToken ct)
    {
        if (!await db.Babies.AnyAsync(b => b.Id != id && !b.PutAway, ct)) throw Problems.NotNow("There has to be one child. Add another first.");
    }

    private async Task<Baby> OneAsync(int id, CancellationToken ct)
    {
        var row = await records.GetAsync<BabyRow>(id, What, Any, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        return ToContract(row, await LostAsync(db, ct), await ColoursAsync(db, ct));
    }

    private static async Task<IReadOnlyDictionary<int, string>> ColoursAsync(FeedingContext db, CancellationToken ct) =>
        ChildColours.Of((await db.Babies.AsNoTracking().Select(b => new { b.Id, b.Colour }).ToListAsync(ct)).Select(b => (b.Id, b.Colour)));

    /// <summary>The child whose profile couldn't be read when it was brought here: the first there was. Null once it's been typed in again.</summary>
    private static async Task<int?> LostAsync(FeedingContext db, CancellationToken ct) => await db.AppSettings.AnyAsync(s => s.Key == Children.Unread, ct) ? await db.Babies.IgnoreQueryFilters([FeedingContext.Deleted]).MinAsync(b => (int?)b.Id, ct) : null;

    private void Apply(BabyRow row, Baby sent)
    {
        var (problems, was) = (new Problems(), ToContract(row, null, null));
        problems.Unless(!sent.HasColour || sent.Colour.Length == 0 || ChildColours.Is(sent.Colour), "colour", "Choose one of the colours.");
        var (name, notes) = (sent.Name.Trim(), sent.Notes.Trim());
        problems.Unless(name.Length <= 60 || name == was.Name, "name", "Use 60 characters or fewer.");
        problems.Unless(notes.Length <= 2000 || notes == was.Notes, "notes", "Use 2000 characters or fewer.");
        problems.Unless(Enum.IsDefined(sent.Sex), "sex", "Choose one.");
        problems.Unless(!sent.HasBirthWeightKg || sent.BirthWeightKg is >= 0.3 and <= 8 || was.HasBirthWeightKg && was.BirthWeightKg == sent.BirthWeightKg, "birth_weight_kg", "Use 0.3 to 8 kg.");
        problems.Unless(!sent.HasBirthLengthCm || sent.BirthLengthCm is >= 20 and <= 70 || was.HasBirthLengthCm && was.BirthLengthCm == sent.BirthLengthCm, "birth_length_cm", "Use 20 to 70 cm.");
        DateOnly? born = null;
        if (sent.BirthDate.Length > 0)
        {
            // It's already tomorrow somewhere.
            var latest = DateOnly.FromDateTime(records.Now.AddHours(14));
            if (!DateOnly.TryParseExact(sent.BirthDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) problems.Add("birth_date", "Enter a date.");
            else if (sent.BirthDate != was.BirthDate)
            {
                problems.Unless(date <= latest, "birth_date", "That day hasn't come yet.");
                problems.Unless(date >= latest.AddYears(-6), "birth_date", "Check the year.");
            }

            born = date;
        }

        problems.ThrowIfAny();
        (row.Name, row.Notes, row.BirthDate) = (name, notes, born);
        row.Sex = sent.Sex switch { BabySex.Female => "female", BabySex.Male => "male", BabySex.Other => "other", _ => "unspecified" };
        row.BirthWeightGrams = sent.HasBirthWeightKg ? decimal.Round((decimal)sent.BirthWeightKg * 1000, 1) : null;
        row.BirthLengthCm = sent.HasBirthLengthCm ? decimal.Round((decimal)sent.BirthLengthCm, 2) : null;
    }

    private static Baby ToContract(BabyRow row, int? lost, IReadOnlyDictionary<int, string>? colours)
    {
        var baby = new Baby
        {
            Id = row.Id, Name = row.Name, BirthDate = row.BirthDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", Notes = row.Notes, UpdateTime = row.UpdatedAt?.ToTimestamp(),
            Sex = row.Sex switch { "female" => BabySex.Female, "male" => BabySex.Male, "other" => BabySex.Other, _ => BabySex.Unspecified },
            ClientId = row.ClientId?.ToString() ?? "", PutAway = row.PutAway, SortOrder = row.SortOrder, DetailsLost = lost == row.Id, Deleted = row.IsDeleted,
        };
        if (row.BirthWeightGrams is { } grams) baby.BirthWeightKg = (double)(grams / 1000);
        if (row.BirthLengthCm is { } length) baby.BirthLengthCm = (double)length;
        if (colours?.GetValueOrDefault(row.Id) is { } colour) baby.Colour = colour;
        if (row.UsualMilkFoodId is { } milk) baby.UsualMilkFoodId = milk;
        return baby;
    }
}
