using Foyer.Host.Data;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Models;

/// <summary>How often each use has been asked for in a day.</summary>
internal interface IModelCount
{
    /// <summary>Takes one of the day's, if there is one.</summary>
    Task<bool> TakeAsync(string use, DateOnly day, int most, CancellationToken ct);
    Task GiveBackAsync(string use, DateOnly day);
    Task<int> UsedAsync(string use, DateOnly day, CancellationToken ct);
    /// <summary>How often the home has asked a model at all that day: for every use, and for everyone's talks with Lumen.</summary>
    Task<int> ForHomeAsync(DateOnly day, CancellationToken ct);
}

/// <summary>In <c>home.model_use</c>, so a restart gives nothing back. Days long past go with what else is old (<see cref="Assistants.AssistantStore.TidyAsync"/>).</summary>
internal sealed class CountInDatabase(IServiceScopeFactory scopes) : IModelCount
{
    // Counted only while there's one left, so several at once can't all be the last.
    public Task<bool> TakeAsync(string use, DateOnly day, int most, CancellationToken ct) => AskAsync(async db =>
    {
        if (most <= 0) return false;
        await db.InsertMissingAsync(new ModelUseEntity { Use = use, Day = day }, ct);
        return await db.ModelUse.Where(u => u.Use == use && u.Day == day && u.Asked < most).ExecuteUpdateAsync(u => u.SetProperty(x => x.Asked, x => x.Asked + 1), ct) == 1;
    });

    public Task GiveBackAsync(string use, DateOnly day) => AskAsync(db => db.ModelUse.Where(u => u.Use == use && u.Day == day && u.Asked > 0).ExecuteUpdateAsync(u => u.SetProperty(x => x.Asked, x => x.Asked - 1)));

    public Task<int> UsedAsync(string use, DateOnly day, CancellationToken ct) => AskAsync(db => db.ModelUse.Where(u => u.Use == use && u.Day == day).Select(u => u.Asked).FirstOrDefaultAsync(ct));

    public Task<int> ForHomeAsync(DateOnly day, CancellationToken ct) => AskAsync(async db =>
        await db.ModelUse.Where(u => u.Day == day).SumAsync(u => u.Asked, ct) + await db.LumenUse.Where(u => u.Day == day).SumAsync(u => u.Answers, ct));

    private async Task<T> AskAsync<T>(Func<HomeDbContext, Task<T>> ask)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await ask(scope.ServiceProvider.GetRequiredService<HomeDbContext>());
    }
}
