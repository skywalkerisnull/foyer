using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Imports;
using Prospera.Server.Transactions;

namespace Prospera.Server.Feeds;

/// <summary>
/// Asks each connection whose turn it is what the banks have. One round has a connection at a time, whatever server it is on: it claims it for ten minutes, says so again with each call, and saves
/// nothing once it has lost it. Everything it logs is a kind or an id: never a name, an amount or anything the provider said.
/// </summary>
internal sealed class FeedRounds(
    IServiceScopeFactory scopes, FeedProviders providers, FeedSecrets secrets, ISettings settings, IZones zones, TimeProvider clock, ILogger<FeedRounds> logger)
{
    /// <summary>What is wrong with a whole connection until somebody has typed another key.</summary>
    private static readonly string[] NeedKey = [nameof(FeedTrouble.KeyRefused), nameof(FeedTrouble.KeyTooWeak), nameof(FeedTrouble.KeyLost)];

    /// <summary>When the last round looked at the home's time of day.</summary>
    private DateTimeOffset? lookedAt;

    /// <summary>Everything that is due, one connection after another.</summary>
    /// <returns>How many were asked.</returns>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        if (!FeedTimes.IsQuiet(clock.GetUtcNow(), zones.Home)) await MoveAsync(ct);
        await PutBackAsync(ct);
        for (var asked = 0; ; asked++)
        {
            var claim = Guid.CreateVersion7();
            if (FeedTimes.IsQuiet(clock.GetUtcNow(), zones.Home) || await ClaimAsync(claim, ct) is not { } turn) return asked;
            await AskAsync(turn.Connection, claim, turn.DueAt, ct);
        }
    }

    /// <summary>Puts in what was wrongly taken for the week before's (<see cref="ImportGrpcService.WeekApartAsync"/>). One that fails keeps nothing else waiting.</summary>
    private async Task PutBackAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            foreach (var (account, payment) in await scope.ServiceProvider.GetRequiredService<ImportGrpcService>().WeekApartAsync(ct))
            {
                await using var own = scopes.CreateAsyncScope();
                own.ServiceProvider.GetRequiredService<CurrentPerson>().GoesOnFor(null, PaymentLinker.Name);
                await own.ServiceProvider.GetRequiredService<ImportGrpcService>().SeparateAsync(account, payment, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Putting back payments that were taken for the week before's failed ({Failure}). It is tried again later.", ex.GetType().Name);
        }
    }

    /// <summary>Books the ordinary turns anew when the home has chosen another time of day.</summary>
    private async Task MoveAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var (db, now, at) = (Db(scope), clock.GetUtcNow(), settings.Get(ProsperaSettings.FeedsAt));
        foreach (var turn in await db.FeedTurns.AsNoTracking().Where(t => !db.FeedConnections.Any(c => c.Id == t.ConnectionId && c.IsPaused)).ToListAsync(ct))
        {
            var due = FeedTimes.Due(turn, isPaused: false, now, zones.Home, at, lookedAt);
            // Unless it became another turn meanwhile, such as when somebody asked for it.
            if (due != turn.DueAt) await db.FeedTurns.Where(t => t.ConnectionId == turn.ConnectionId && t.DueAt == turn.DueAt && t.ClaimedBy == turn.ClaimedBy && t.Failures == 0).ExecuteUpdateAsync(set => set.SetProperty(t => t.DueAt, due), ct);
        }

        lookedAt = now;
    }

    /// <summary>A turn as it was when a round claimed it.</summary>
    private sealed record Claimed(Guid Connection, DateTimeOffset DueAt);

    private async Task<Claimed?> ClaimAsync(Guid claim, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var now = clock.GetUtcNow();
        var found = await Db(scope).Database.SqlQuery<Claimed>(
            $"""
            UPDATE feed_turns SET claimed_by = {claim}, claimed_until = {now + FeedTimes.Claim}
            WHERE connection_id = (
                SELECT t.connection_id FROM feed_turns t JOIN feed_connections c ON c.id = t.connection_id
                WHERE t.due_at <= {now} AND (t.claimed_until IS NULL OR t.claimed_until <= {now}) AND NOT c.is_paused AND (c.trouble IS NULL OR c.trouble <> ALL ({NeedKey}))
                ORDER BY t.due_at LIMIT 1 FOR UPDATE OF t SKIP LOCKED)
            RETURNING connection_id AS "Connection", due_at AS "DueAt"
            """).ToListAsync(ct);
        return found.Count == 0 ? null : found[0];
    }

    private async Task AskAsync(Guid id, Guid claim, DateTimeOffset dueAt, CancellationToken ct)
    {
        (FeedTrouble? trouble, TimeSpan? after, var hasFailed) = (null, null, false);
        try
        {
            hasFailed = !await ReadAsync(id, claim, ct);
        }
        catch (ClaimLostException)
        {
            // Removed, or another round's by now. Nothing of it is this one's to write down.
            return;
        }
        catch (FeedException ex)
        {
            (trouble, after, hasFailed) = (ex.Trouble, ex.After, true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Its words could be a payment's.
            logger.LogWarning("Reading bank feed {Feed} failed ({Failure}). It is tried again later.", id, ex.GetType().Name);
            (trouble, hasFailed) = (FeedTrouble.TryLater, true);
        }

        await FinishAsync(id, claim, dueAt, trouble, after, hasFailed, ct);
    }

    private async Task FinishAsync(Guid id, Guid claim, DateTimeOffset dueAt, FeedTrouble? trouble, TimeSpan? after, bool hasFailed, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = Db(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM feed_turns WHERE connection_id = {id} FOR UPDATE", ct);
        if (await db.FeedTurns.SingleOrDefaultAsync(t => t.ConnectionId == id && t.ClaimedBy == claim, ct) is not { } turn) return;
        var (now, at) = (clock.GetUtcNow(), settings.Get(ProsperaSettings.FeedsAt));
        (turn.ClaimedBy, turn.ClaimedUntil) = (null, null);
        turn.Failures = hasFailed ? turn.Failures + 1 : 0;
        // Somebody wanted it again meanwhile, such as by matching an account that this round didn't know of: that turn stands. After a failure it waits all the same, as the provider may have said to.
        var isWantedAgain = !hasFailed && turn.DueAt != dueAt;
        // What isn't as documented won't be in an hour either.
        if (!isWantedAgain) turn.DueAt = !hasFailed || trouble == FeedTrouble.NotUnderstood ? FeedTimes.Next(now, zones.Home, at, id) : FeedTimes.Retry(now, zones.Home, at, id, turn.Failures, after);
        await db.SaveChangesAsync(ct);
        await db.FeedConnections.Where(c => c.Id == id).ExecuteUpdateAsync(
            set => set.SetProperty(c => c.Trouble, trouble).SetProperty(c => c.AnsweredAt, c => hasFailed ? c.AnsweredAt : now), ct);
        await transaction.CommitAsync(ct);
    }

    /// <returns>Whether every bank answered, and everything that was read could be written down.</returns>
    private async Task<bool> ReadAsync(Guid id, Guid claim, CancellationToken ct)
    {
        FeedConnectionEntity connection;
        await using (var scope = scopes.CreateAsyncScope())
        {
            connection = await Db(scope).FeedConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new ClaimLostException();
        }

        var provider = providers.Find(connection.Provider) ?? throw new FeedException(FeedTrouble.NotSupported);
        var access = new FeedAccess(secrets.Open(id, connection.Secret), new ClaimedPace(new FeedPace(scopes, clock, connection.LimitedBy, provider.Info.BetweenCalls), () => RenewAsync(id, claim, ct)));

        var isLate = false;
        if (await IsListDueAsync(connection, ct))
        {
            var banks = await provider.ListBanksAsync(access, ct);
            await WriteListAsync(id, claim, banks, ct);
            isLate = banks.Any(b => b.Trouble == FeedTrouble.TryLater);
        }

        var due = await DueAsync(id, ct);
        if (due.Count == 0) return !isLate;
        var balances = await BalancesAsync(provider, access, due, ct);
        var (allSaved, skipped, apart, showsPending) = (!isLate, new HashSet<Guid>(), new List<Due>(), settings.Get(ProsperaSettings.ShowPending));
        foreach (var account in due)
        {
            if (skipped.Contains(account.BankId)) continue;
            FeedRead read;
            try
            {
                read = await provider.ReadAsync(access, account.Ref, account.From, account.To, ct);
            }
            catch (FeedException ex) when (ex.Trouble == FeedTrouble.ApprovalNeeded)
            {
                await RenewAsync(id, claim, ct);
                await SayOfBankAsync(account.BankId, ex, ct);
                skipped.Add(account.BankId);
                continue;
            }
            catch (FeedException ex) when (ex.Trouble is FeedTrouble.AccountGone or FeedTrouble.NotSupported or FeedTrouble.NotUnderstood)
            {
                // The others may still be good.
                await RenewAsync(id, claim, ct);
                await SayOfAccountAsync(account.Id, ex.Trouble, ct);
                continue;
            }

            try
            {
                await using var scope = scopes.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<CurrentPerson>().GoesOnFor(null, PaymentLinker.Name);
                if (await scope.ServiceProvider.GetRequiredService<ImportGrpcService>().TakeInAsync(new(account.Id, claim, read, balances.GetValueOrDefault(account.Ref)), ct) == FetchedState.Dropped) continue;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Nothing of this account was saved, and it keeps none of the others waiting.
                logger.LogWarning("Saving what was fetched for bank feed account {Account} failed ({Failure}). It is read again later.", account.Id, ex.GetType().Name);
                allSaved = false;
                continue;
            }

            if (!showsPending) await ForgetPendingAsync(account.Id, ct);
            else if (read.Pending is { } pending) await SavePendingAsync(account.Id, claim, pending, ct);
            else apart.Add(account);
        }

        foreach (var account in apart)
        {
            if (!await ReadPendingAsync(provider, access, account, claim, ct)) break;
        }

        return allSaved;
    }

    /// <summary>
    /// Asks for one account's payments on their way. Whatever comes of it, the settled ones are saved, the connection has no trouble for it and its next turn is when it was. The list there was stays, with its own time.
    /// </summary>
    /// <returns>Whether to ask for the next account's.</returns>
    private async Task<bool> ReadPendingAsync(IBankFeedProvider provider, FeedAccess access, Due account, Guid claim, CancellationToken ct)
    {
        try
        {
            if (await provider.PendingAsync(access, account.Ref, account.To, ct) is { } pending) await SavePendingAsync(account.Id, claim, pending, ct);
            return true;
        }
        catch (FeedException ex)
        {
            logger.LogInformation("The pending payments of bank feed account {Account} weren't read ({Trouble}).", account.Id, ex.Trouble);
            return ex.Trouble is FeedTrouble.AccountGone or FeedTrouble.NotSupported or FeedTrouble.NotUnderstood or FeedTrouble.ApprovalNeeded;
        }
    }

    private async Task SavePendingAsync(Guid account, Guid claim, FeedPending pending, CancellationToken ct)
    {
        if (!pending.IsWhole) return;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PendingPayments>().WriteAsync(account, claim, pending.Rows, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Saving the pending payments of bank feed account {Account} failed ({Failure}).", account, ex.GetType().Name);
        }
    }

    private async Task ForgetPendingAsync(Guid account, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await PendingPayments.ForgetAsync(Db(scope), [account], ct);
    }

    /// <summary>An account to read, and the days to ask for.</summary>
    private sealed record Due(Guid Id, Guid BankId, FeedAccountRef Ref, DateOnly From, DateOnly To);

    /// <summary>Those that somebody matched to an open account, unless they were read within the last six hours.</summary>
    private async Task<List<Due>> DueAsync(Guid connection, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = Db(scope);
        var today = scope.ServiceProvider.GetRequiredService<Infrastructure.HouseholdClock>().Today();
        var before = clock.GetUtcNow() - FeedTimes.Apart;
        var found = await (
            from f in db.FeedAccounts.AsNoTracking()
            join b in db.FeedBanks on f.BankId equals b.Id
            join a in db.Accounts on f.AccountId equals a.Id
            where b.ConnectionId == connection && b.Trouble == null && f.IsThere && f.IsOurCurrency && (f.State == FeedAccountState.First || f.State == FeedAccountState.On)
                && a.ClosedOn == null && a.Source == BalanceSource.Transactions && (f.FetchedAt == null || f.FetchedAt <= before)
            orderby b.Name, b.Id, f.Name, f.Id
            select new { Feed = f, BankRef = b.Ref, Last = db.Transactions.Where(t => t.AccountId == a.Id && t.ImportId != null && t.Date <= today).Max(t => (DateOnly?)t.Date) }).ToListAsync(ct);
        return found.ConvertAll(f => new Due(f.Feed.Id, f.Feed.BankId, new(secrets.OpenRef(connection, f.BankRef), secrets.OpenRef(connection, f.Feed.Ref)), f.Feed.NextFrom(f.Last, today), today));
    }

    /// <summary>None when the provider hasn't them: the payments are as good without.</summary>
    private static async Task<IReadOnlyDictionary<FeedAccountRef, FeedBalance>> BalancesAsync(IBankFeedProvider provider, FeedAccess access, List<Due> due, CancellationToken ct)
    {
        try
        {
            return await provider.BalancesAsync(access, [.. due.Select(d => d.Ref)], ct);
        }
        catch (FeedException ex) when (ex.Trouble is FeedTrouble.NotSupported or FeedTrouble.NotUnderstood or FeedTrouble.AccountGone or FeedTrouble.ApprovalNeeded)
        {
            return new Dictionary<FeedAccountRef, FeedBalance>();
        }
    }

    /// <summary>Once a day, and whenever a bank had something wrong: that is how it shows that somebody put it right.</summary>
    private async Task<bool> IsListDueAsync(FeedConnectionEntity connection, CancellationToken ct)
    {
        if (connection.ListedAt is not { } listed || listed <= clock.GetUtcNow() - FeedTimes.Apart) return true;
        await using var scope = scopes.CreateAsyncScope();
        return await Db(scope).FeedBanks.AnyAsync(b => b.ConnectionId == connection.Id && b.Trouble != null, ct);
    }

    /// <summary>Writes down the banks and accounts there are. One that is gone stays while it's matched, so that the page can say so.</summary>
    private async Task WriteListAsync(Guid connection, Guid claim, IReadOnlyList<FeedBank> banks, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var (db, prints) = (Db(scope), scope.ServiceProvider.GetRequiredService<ImportSecrets>());
        var keyed = await prints.FeedPrintsAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // What another key saw, or somebody paused meanwhile, isn't written over what is there.
        if ((await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM feed_turns WHERE connection_id = {connection} AND claimed_by = {claim} FOR UPDATE").ToListAsync(ct)).Count == 0) throw new ClaimLostException();
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM feed_accounts WHERE bank_id IN (SELECT id FROM feed_banks WHERE connection_id = {connection}) ORDER BY id FOR NO KEY UPDATE", ct);
        var known = await db.FeedBanks.Where(b => b.ConnectionId == connection).ToListAsync(ct);
        var bankIds = known.Select(b => b.Id).ToList();
        var accounts = await db.FeedAccounts.Where(a => bankIds.Contains(a.BankId)).ToListAsync(ct);
        foreach (var bank in banks.DistinctBy(b => b.Id))
        {
            var row = known.Find(b => b.RefPrint == Print(bank.Id));
            if (row is null) db.FeedBanks.Add(row = new() { Id = Guid.CreateVersion7(), ConnectionId = connection, RefPrint = Print(bank.Id), Ref = [] });
            // Anew each time, so that it can be opened again after the keys that protected it were lost.
            row.Ref = secrets.ProtectRef(connection, bank.Id);
            (row.Name, row.Trouble, row.FixAt, row.ApprovedUntil) = (bank.Name ?? row.Name, bank.Trouble, Fits(bank.FixAt), bank.ApprovedUntil);
            // While there is trouble nothing is known of its accounts.
            if (bank.Trouble is not null) continue;
            var its = accounts.Where(a => a.BankId == row.Id).ToList();
            foreach (var account in bank.Accounts.DistinctBy(a => a.Ref))
            {
                var at = its.Find(a => a.RefPrint == Print(account.Ref.Account));
                if (at is null) db.FeedAccounts.Add(at = new() { Id = Guid.CreateVersion7(), BankId = row.Id, RefPrint = Print(account.Ref.Account), Ref = [] });
                at.Ref = secrets.ProtectRef(connection, account.Ref.Account);
                var (number, bsb) = await prints.PrintsAsync(account.About, ct);
                (at.Name, at.LastFour, at.Kind, at.NumberPrint, at.BsbPrint, at.IsOurCurrency, at.IsThere) = (account.About.Name, account.About.LastFour, account.About.Kind, number, bsb, account.IsOurCurrency, true);
                if (at.Trouble == FeedTrouble.AccountGone) at.Trouble = null;
            }

            foreach (var gone in its.Where(a => !bank.Accounts.Any(b => Print(b.Ref.Account) == a.RefPrint))) Lose(gone);
        }

        foreach (var gone in known.Where(b => !banks.Any(other => Print(other.Id) == b.RefPrint)))
        {
            var its = accounts.Where(a => a.BankId == gone.Id).ToList();
            its.ForEach(Lose);
            if (its.TrueForAll(a => a.AccountId is null)) db.FeedBanks.Remove(gone);
            else (gone.Trouble, gone.FixAt) = (FeedTrouble.AccountGone, null);
        }

        await db.SaveChangesAsync(ct);
        await db.FeedConnections.Where(c => c.Id == connection).ExecuteUpdateAsync(set => set.SetProperty(c => c.ListedAt, clock.GetUtcNow()), ct);
        await transaction.CommitAsync(ct);

        void Lose(FeedAccountEntity account)
        {
            if (account.AccountId is null) db.FeedAccounts.Remove(account);
            else (account.IsThere, account.Trouble) = (false, FeedTrouble.AccountGone);
        }

        string Print(string id) => keyed.Of("ref " + id);
        static string? Fits(Uri? address) => address?.AbsoluteUri is { Length: <= FeedConnectionEntity.AddressMax } text ? text : null;
    }

    private async Task SayOfBankAsync(Guid id, FeedException trouble, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var fixAt = trouble.FixAt?.AbsoluteUri is { Length: <= FeedConnectionEntity.AddressMax } address ? address : null;
        await Db(scope).FeedBanks.Where(b => b.Id == id).ExecuteUpdateAsync(set => set.SetProperty(b => b.Trouble, trouble.Trouble).SetProperty(b => b.FixAt, fixAt), ct);
    }

    private async Task SayOfAccountAsync(Guid id, FeedTrouble trouble, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await Db(scope).FeedAccounts.Where(a => a.Id == id).ExecuteUpdateAsync(set => set.SetProperty(a => a.Trouble, trouble), ct);
    }

    private async Task RenewAsync(Guid id, Guid claim, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var until = clock.GetUtcNow() + FeedTimes.Claim;
        if (await Db(scope).FeedTurns.Where(t => t.ConnectionId == id && t.ClaimedBy == claim).ExecuteUpdateAsync(set => set.SetProperty(t => t.ClaimedUntil, until), ct) == 0) throw new ClaimLostException();
    }

    private static ProsperaDbContext Db(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();

    /// <summary>A provider's pace, which also says with each call that the round still has the connection.</summary>
    private sealed class ClaimedPace(IFeedPace pace, Func<Task> renew) : IFeedPace
    {
        public async Task TurnAsync(CancellationToken ct)
        {
            await pace.TurnAsync(ct);
            await renew();
        }

        public Task HoldAsync(TimeSpan time, CancellationToken ct) => pace.HoldAsync(time, ct);
    }

    private sealed class ClaimLostException : Exception;
}

/// <summary>Looks every five minutes whose turn it is, and at once when somebody asks on the page.</summary>
internal sealed class FeedWorker(IServiceScopeFactory scopes, FeedRounds rounds, TimeProvider clock, ILogger<FeedWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Between = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim asked = new(0, 1);

    /// <summary>Somebody is waiting for it. On another server it's seen within five minutes.</summary>
    public void Wake()
    {
        try
        {
            asked.Release();
        }
        catch (SemaphoreFullException)
        {
            // It is about to look already.
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                await RoundAsync(scopes, rounds, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Looking for bank feeds to read failed ({Failure}). It is tried again in five minutes.", ex.GetType().Name);
            }

            using var either = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            await Task.WhenAny(Task.Delay(Between, clock, either.Token), asked.WaitAsync(either.Token));
            await either.CancelAsync();
            stoppingToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Not while Prospera is turned off. The first round after does what is due.</summary>
    public static async Task<int> RoundAsync(IServiceScopeFactory scopes, FeedRounds rounds, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
        // Most homes have none, and then there is nothing to trace every five minutes either.
        if (!await scope.ServiceProvider.GetRequiredService<IParts>().IsOnAsync(ProsperaModule.Id, ct) || !await db.FeedTurns.AnyAsync(ct)) return 0;
        var count = 0;
        await Telemetry.RoundAsync(ProsperaModule.Id, "bank feeds", async () => count = await rounds.RunAsync(ct));
        return count;
    }
}
