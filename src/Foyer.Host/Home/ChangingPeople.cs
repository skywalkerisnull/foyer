using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>
/// One change at a time to who's who in a home: removing, merging, linking, moving a sign-in, saying who one is, confirming it, and what someone may do. A merge or removal has the turn from its first question to
/// its last, and every part is asked in between. So it's a row of the home's (ADR-0028), with who has it and until when, and no connection is held: it's made longer while the work goes on, and one whose container
/// stopped runs out. Whoever finishes calls <see cref="ChangingTurn.StillMineAsync"/> just before they commit. Signing in doesn't wait for it, only for <see cref="PersonDirectory.OneAtATimeAsync"/>, which nothing
/// holds while a part is asked; one that needs both takes this first.
/// </summary>
public sealed partial class ChangingPeople(IServiceScopeFactory scopes, ILogger<ChangingPeople> log)
{
    internal const string Busy = "Someone is changing who's who just now. Try again in a moment.";

    /// <summary>How long whoever asks waits before they're told to try again.</summary>
    internal TimeSpan Wait { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a turn is good for without being made longer. The database's clock counts, as containers' can differ.</summary>
    internal TimeSpan Lasts { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Until it's disposed of, or this container stops and its time is up.</summary>
    public async Task<ChangingTurn> BeginAsync(CancellationToken ct)
    {
        var (home, holder, waited) = (CurrentHome.Id, Guid.NewGuid(), System.Diagnostics.Stopwatch.StartNew());
        while (!await TakeAsync(home, holder, ct))
        {
            if (waited.Elapsed > Wait) throw RpcErrors.FailedPrecondition(Busy);
            await Task.Delay(100, ct);
        }

        // Made longer three times before it runs out, for when the database is too busy to answer.
        return new ChangingTurn(home, holder, Lasts / 4, ct => InItAsync(db => LongerAsync(db, home, holder, ct)), () => InItAsync(db => LetGoAsync(db, home, holder)), NotLonger);

        // Whoever lets go of it may be in no home by then.
        async Task<bool> InItAsync(Func<HomeDbContext, Task<bool>> ask)
        {
            using var _ = CurrentHome.Be(home);
            return await WithAsync(ask);
        }
    }

    /// <summary>Whether someone has the turn now.</summary>
    public Task<bool> IsTakenAsync(CancellationToken ct)
    {
        var home = CurrentHome.Id;
        return WithAsync(db => db.ChangingPeople.AnyAsync(c => c.HouseholdId == home && c.Until > DateTimeOffset.UtcNow, ct));
    }

    private Task<bool> TakeAsync(Guid home, Guid holder, CancellationToken ct) => WithAsync(async db =>
    {
        if (await FreeAsync() == 1) return true;
        if (await db.ChangingPeople.AnyAsync(c => c.HouseholdId == home, ct)) return false;
        // The home's first.
        await db.InsertMissingAsync(new ChangingPeopleEntity { HouseholdId = home }, ct);
        return await FreeAsync() == 1;

        // One statement: of two at once the second finds it taken.
        Task<int> FreeAsync() => db.ChangingPeople.Where(c => c.HouseholdId == home && (c.Until == null || c.Until <= DateTimeOffset.UtcNow))
            .ExecuteUpdateAsync(c => c.SetProperty(x => x.Holder, holder).SetProperty(x => x.Until, x => DateTimeOffset.UtcNow.AddSeconds(Lasts.TotalSeconds)), ct);
    });

    private async Task<bool> LongerAsync(HomeDbContext db, Guid home, Guid holder, CancellationToken ct) =>
        await db.ChangingPeople.Where(c => c.HouseholdId == home && c.Holder == holder).ExecuteUpdateAsync(c => c.SetProperty(x => x.Until, x => DateTimeOffset.UtcNow.AddSeconds(Lasts.TotalSeconds)), ct) == 1;

    private static async Task<bool> LetGoAsync(HomeDbContext db, Guid home, Guid holder) =>
        await db.ChangingPeople.Where(c => c.HouseholdId == home && c.Holder == holder).ExecuteUpdateAsync(c => c.SetProperty(x => x.Holder, (Guid?)null).SetProperty(x => x.Until, (DateTimeOffset?)null), CancellationToken.None) == 1;

    private async Task<T> WithAsync<T>(Func<HomeDbContext, Task<T>> ask)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await ask(scope.ServiceProvider.GetRequiredService<HomeDbContext>());
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The turn to change who's who couldn't be made longer or let go. It ends by itself")]
    private partial void NotLonger(Exception ex);
}

/// <summary>A turn at changing who's who, until it's disposed of.</summary>
public sealed class ChangingTurn : IAsyncDisposable
{
    private readonly Guid home, holder;
    private readonly Func<Task<bool>> letGo;
    private readonly Action<Exception> failed;
    private readonly CancellationTokenSource over = new();
    private readonly Task longer;

    internal ChangingTurn(Guid home, Guid holder, TimeSpan each, Func<CancellationToken, Task<bool>> longer, Func<Task<bool>> letGo, Action<Exception> failed)
    {
        (this.home, this.holder, this.letGo, this.failed) = (home, holder, letGo, failed);
        this.longer = KeepAsync(each, longer);
    }

    /// <summary>
    /// Fails when another has begun meanwhile. Called in the transaction of the last change, as the last thing before it's committed: nobody else can begin until then, and nothing it did is kept if it fails.
    /// </summary>
    internal async Task StillMineAsync(HomeDbContext db, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("It has to be in the transaction of the last change.");
        if (await db.ChangingPeople.AsNoTracking().Where(c => c.HouseholdId == home && c.Holder == holder).ForUpdate().FirstOrDefaultAsync(ct) is null) throw RpcErrors.FailedPrecondition(ChangingPeople.Busy);
    }

    private async Task KeepAsync(TimeSpan each, Func<CancellationToken, Task<bool>> longer)
    {
        using var timer = new PeriodicTimer(each);
        try
        {
            while (await timer.WaitForNextTickAsync(over.Token))
            {
                try
                {
                    // Another has it: whoever finishes finds out.
                    if (!await longer(over.Token)) return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed(ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // It's over.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (over.IsCancellationRequested) return;
        await over.CancelAsync();
        await longer;
        try
        {
            await letGo();
        }
        catch (Exception ex)
        {
            // What was done stands, and the turn ends by itself.
            failed(ex);
        }
    }
}
