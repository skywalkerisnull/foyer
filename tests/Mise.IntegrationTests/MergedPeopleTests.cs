using Foyer.Tests;
using Foyer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mise.Server.Data;
using Mise.Server.Household;

namespace Mise.IntegrationTests;

/// <summary>Two entries in Mise for one person: everything that named the second names the first, and nothing is there twice.</summary>
[Collection(MiseCollection.Second)]
public class MergedPeopleTests(MiseFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Everything_that_named_the_second_names_the_first()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MiseDbContext>().AsTheOwner(scope.ServiceProvider, "mise");
        // Nothing of this is kept. Without foreign keys meanwhile, each row can stand by itself.
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        await db.Database.ExecuteSqlAsync($"SET LOCAL session_replication_role = replica", Ct);
        var (now, day) = (DateTimeOffset.UtcNow, new DateOnly(2031, 3, 1));
        var (keep, other, cook, second, meal, lunch) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        byte[] words = [1];
        CookHelpMessageEntity Asked(Guid who, short state) => new() { Id = Guid.NewGuid(), SessionId = cook, PersonId = who, StepNumber = 1, Question = words, State = state, AskedAt = now };
        CookHelpPhotoEntity Photo(Guid who, Guid session) => new() { Id = Guid.NewGuid(), SessionId = session, PersonId = who, Content = words, Width = 1, Height = 1, SizeBytes = 1, AddedAt = now };
        db.AddRange(
            // What only the second has.
            new CookSessionEntity { Id = cook, RecipeId = Guid.NewGuid(), Servings = 2, State = 1, StartedBy = other, CreatedAt = now },
            new CookSessionStepEntity { SessionId = cook, Number = 1, ClaimedBy = other, DoneBy = other, DoneAt = now },
            new CookSessionTickEntity { SessionId = cook, IngredientIndex = 1, PersonId = other, TickedAt = now },
            new CookSessionTimerEntity { Id = Guid.NewGuid(), SessionId = cook, Label = "Rice", DurationSeconds = 600, State = 2, StartedBy = other, CreatedAt = now },
            new KitchenTimerEntity { Id = Guid.NewGuid(), Label = "Eggs", DurationSeconds = 600, State = 2, StartedAt = now, CreatedBy = other, CreatedAt = now, UpdatedAt = now },
            new MealEntryPartEntity { EntryId = meal, Number = 1, DoneAt = now, DoneBy = other },
            new MealVoteEntity { EntryId = meal, VoterSubject = "second", PersonId = other, CreatedAt = now },
            new RecipeNoteEntity { Id = Guid.NewGuid(), RecipeId = Guid.NewGuid(), Text = "Less salt", PersonId = other, CreatedAt = now },
            new RecipeChangesEntity { Id = Guid.NewGuid(), RecipeId = Guid.NewGuid(), Source = RecipeChangesEntity.FromCook, State = RecipeChangesEntity.Made, CreatedAt = now, MadeAt = now, MadeBy = other },
            // What both have: the same meal and day, and one that's only the second's.
            new CookSessionCookEntity { SessionId = cook, PersonId = keep, JoinedAt = now }, new CookSessionCookEntity { SessionId = cook, PersonId = other, JoinedAt = now }, new CookSessionCookEntity { SessionId = second, PersonId = other, JoinedAt = now },
            new MealEntryCookEntity { EntryId = meal, PersonId = keep }, new MealEntryCookEntity { EntryId = meal, PersonId = other }, new MealEntryCookEntity { EntryId = lunch, PersonId = other },
            new MealEntryEaterEntity { EntryId = meal, PersonId = keep }, new MealEntryEaterEntity { EntryId = meal, PersonId = other }, new MealEntryEaterEntity { EntryId = lunch, PersonId = other },
            new AbsenceEntity { PersonId = keep, Date = day, Slot = 4, Note = "Theirs", CreatedAt = now }, new AbsenceEntity { PersonId = other, Date = day, Slot = 4, Note = "The other's", CreatedAt = now }, new AbsenceEntity { PersonId = other, Date = day, Slot = 2, CreatedAt = now },
            new CookHelpUseEntity { PersonId = keep, Day = day, Asked = 3 }, new CookHelpUseEntity { PersonId = other, Day = day, Asked = 4 }, new CookHelpUseEntity { PersonId = other, Day = day.AddDays(1), Asked = 1 },
            Asked(keep, CookHelpMessageEntity.Asking), Asked(other, CookHelpMessageEntity.Asking), Asked(other, CookHelpMessageEntity.Answered),
            Photo(keep, cook), Photo(other, cook), Photo(other, second));
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        // Another column that names somebody needs a row above.
        foreach (var column in MergedPeople.Naming(db)) Assert.True(await db.AnyNamesAsync([column], other, Ct), $"{column} has nothing of the second's here.");

        await MergedPeople.GiveAsync(db, other, keep, Ct);

        foreach (var column in MergedPeople.Naming(db)) Assert.Equal((column.ToString(), false, true), (column.ToString(), await db.AnyNamesAsync([column], other, Ct), await db.AnyNamesAsync([column], keep, Ct)));
        Assert.Equal(2, await db.Set<CookSessionCookEntity>().CountAsync(c => c.PersonId == keep, Ct));
        Assert.Equal(2, await db.Set<MealEntryCookEntity>().CountAsync(c => c.PersonId == keep, Ct));
        Assert.Equal(2, await db.MealEntryEaters.CountAsync(c => c.PersonId == keep, Ct));
        Assert.Equal([(2, ""), (4, "Theirs")], (await db.Absences.Where(a => a.PersonId == keep).OrderBy(a => a.Slot).Select(a => new { a.Slot, a.Note }).ToListAsync(Ct)).Select(a => ((int)a.Slot, a.Note)));
        // Asking was spent by the one person they are, so it adds up.
        Assert.Equal([7, 1], await db.CookHelpUses.Where(u => u.PersonId == keep).OrderBy(u => u.Day).Select(u => u.Asked).ToListAsync(Ct));
        Assert.Equal([1, 2], (await db.CookHelpMessages.Where(m => m.PersonId == keep).OrderBy(m => m.State).Select(m => m.State).ToListAsync(Ct)).Select(s => (int)s));
        Assert.Equal(2, await db.CookHelpPhotos.CountAsync(p => p.PersonId == keep, Ct));
    }
}
