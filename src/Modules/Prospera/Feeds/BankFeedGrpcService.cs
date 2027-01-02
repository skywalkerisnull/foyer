using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Google.Protobuf.WellKnownTypes;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Imports;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Feeds;

/// <summary>The connections to companies that read banks, and which account is which. It asks a provider only to try what was typed: everything else is the rounds' (<see cref="FeedRounds"/>).</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class BankFeedGrpcService(
    ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, HouseholdClock household, AccountBalances balances, FeedProviders providers, FeedSecrets secrets, IServiceProvider services, TimeProvider time, PendingPayments pending, ISettings settings, IZones zones)
    : BankFeedService.BankFeedServiceBase
{
    /// <summary>More than two adults need, and few enough for one page.</summary>
    private const int Most = 10;
    private const int ValueMax = 2000;

    /// <summary>How long somebody waits for a provider with the form open.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public override Task<ListFeedProvidersResponse> ListFeedProviders(ListFeedProvidersRequest request, ServerCallContext context) => Task.FromResult(new ListFeedProvidersResponse
    {
        Providers =
        {
            providers.All.Select(p => p.Info).OrderBy(i => i.Name, StringComparer.Ordinal).Select(i => new FeedProvider
            {
                Id = i.Id, Name = i.Name, Before = { i.Before },
                Fields = { i.Fields.Select(f => new FeedProviderField { Id = f.Id, Label = f.Label, Help = f.Help, IsSecret = f.IsSecret }) },
                Links = { i.Links.Select(l => new FeedProviderLink { Label = l.Label, Address = l.Address.AbsoluteUri }) },
            }),
        },
    });

    public override async Task<ListPendingPaymentsResponse> ListPendingPayments(ListPendingPaymentsRequest request, ServerCallContext context) => new()
    {
        Accounts = { (await pending.ReadAsync(request.AccountId.Length == 0 ? null : RpcErrors.ParseId("account_id", request.AccountId), context.CancellationToken)).Select(PendingPayments.ToMessage) },
    };

    public override async Task<ListBankFeedsResponse> ListBankFeeds(ListBankFeedsRequest request, ServerCallContext context) => new() { Feeds = { await ReadAsync(null, context.CancellationToken) } };

    [Authorize(Policy = ProsperaPolicies.Change)]
    [Fresh(FreshFor.Bank)]
    public override async Task<CreateBankFeedResponse> CreateBankFeed(CreateBankFeedRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var provider = providers.Find(request.Provider) ?? throw RpcErrors.Invalid("provider", "Choose one.");
        var name = read.Line("name", request.Name, FeedConnectionEntity.NameMax);
        read.ThrowIfInvalid();
        var person = await current.RequireAsync(ct);
        if (await db.FeedConnections.CountAsync(ct) >= Most) throw RpcErrors.Precondition($"There can be at most {Most} connections. Remove one first.");
        var values = Read(provider, request.Values);
        var check = await TryAsync(provider, values, null, ct);

        var (id, now) = (Guid.CreateVersion7(), time.GetUtcNow());
        var connection = new FeedConnectionEntity
        {
            Id = id, Provider = provider.Info.Id, Name = name.Length > 0 ? name : provider.Info.Name, AddedBy = person.Id, AddedAt = now, Secret = secrets.Protect(id, values), LimitedBy = check.LimitedBy, CanDoMore = check.CanDoMore,
        };
        db.FeedConnections.Add(connection);
        db.FeedTurns.Add(new() { ConnectionId = id, DueAt = now });
        changes.Record(RecordTypes.BankFeed, id, "created", FieldChange.Between([], Describe(connection)));
        await db.SaveChangesAsync(ct);
        Wake();
        return new() { Feed = await OneAsync(id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    [Fresh(FreshFor.Bank)]
    public override async Task<SetBankFeedKeyResponse> SetBankFeedKey(SetBankFeedKeyRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        var provider = providers.Find((await db.FeedConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw RpcErrors.NotFound("Connection")).Provider)
            ?? throw RpcErrors.Precondition("This version of Prospera can’t ask that company any more.");
        var values = Read(provider, request.Values);
        var check = await TryAsync(provider, values, id, ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // A round that is still at it with the old one loses the connection, and so can't write down that it was refused.
        var turn = await LockTurnAsync(id, ct);
        var connection = await db.FeedConnections.SingleAsync(c => c.Id == id, ct);
        (connection.Secret, connection.LimitedBy, connection.CanDoMore, connection.Trouble, connection.ListedAt) = (secrets.Protect(id, values), check.LimitedBy, check.CanDoMore, null, null);
        (turn.DueAt, turn.ClaimedBy, turn.ClaimedUntil, turn.Failures) = (time.GetUtcNow(), null, null, 0);
        changes.Record(RecordTypes.BankFeed, id, "key_changed", [new("name", connection.Name, connection.Name)]);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        Wake();
        return new() { Feed = await OneAsync(id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<PauseBankFeedResponse> PauseBankFeed(PauseBankFeedRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var turn = await LockTurnAsync(id, ct);
        var connection = await db.FeedConnections.SingleAsync(c => c.Id == id, ct);
        if (connection.IsPaused != request.IsPaused)
        {
            connection.IsPaused = request.IsPaused;
            // A round that is at it stops before its next call, and saves nothing more.
            (turn.ClaimedBy, turn.ClaimedUntil) = (null, null);
            if (request.IsPaused) await PendingPayments.ForgetAsync(db, await (from f in db.FeedAccounts join b in db.FeedBanks on f.BankId equals b.Id where b.ConnectionId == id select f.Id).ToListAsync(ct), ct);
            else turn.DueAt = time.GetUtcNow();
            changes.Record(RecordTypes.BankFeed, id, request.IsPaused ? "paused" : "resumed", [new("name", connection.Name, connection.Name)]);
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        if (!request.IsPaused) Wake();
        return new() { Feed = await OneAsync(id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<FetchBankFeedResponse> FetchBankFeed(FetchBankFeedRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var turn = await LockTurnAsync(id, ct);
            var connection = await db.FeedConnections.AsNoTracking().SingleAsync(c => c.Id == id, ct);
            if (connection.IsPaused) throw RpcErrors.Precondition("This connection is paused. Go on with it first.");
            if (connection.Trouble?.NeedsKey() == true) throw RpcErrors.Precondition("This connection needs its key typed again first.");
            turn.DueAt = time.GetUtcNow();
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        Wake();
        return new() { Feed = await OneAsync(id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DeleteBankFeedResponse> DeleteBankFeed(DeleteBankFeedRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockTurnAsync(id, ct);
        var its = await (from f in db.FeedAccounts join b in db.FeedBanks on f.BankId equals b.Id where b.ConnectionId == id select f.Id).ToListAsync(ct);
        await DiscardAsync(its, ct);
        var connection = await db.FeedConnections.SingleAsync(c => c.Id == id, ct);
        changes.Record(RecordTypes.BankFeed, id, "deleted", FieldChange.Between(Describe(connection), []));
        await db.SaveChangesAsync(ct);
        // Whatever a round wrote to it meanwhile.
        await db.FeedConnections.Where(c => c.Id == id).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    public override async Task<GetBankFeedAccountResponse> GetBankFeedAccount(GetBankFeedAccountRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var connection = await ConnectionOfAsync(id, ct);
        var feed = (await ReadAsync(connection.Id, ct))[0];
        var bank = feed.Banks.First(b => b.Accounts.Any(a => a.Id == request.Id));
        var account = bank.Accounts.First(a => a.Id == request.Id);
        feed.Banks.Clear();
        bank.Accounts.Clear();
        var targets = await TargetsAsync(ct);
        var response = new GetBankFeedAccountResponse { Account = account, Feed = feed, Bank = bank, NewFetchFrom = FeedDays.From(true, null, null, null, household.Today()).ToProto() };
        response.Targets.AddRange(targets.Where(t => t.FeedAccountId != id).Select(t => new BankFeedTarget { AccountId = t.Id.ToString(), FetchFrom = t.From.ToProto(), IsCarriedOn = t.FeedAccountId is not null, IsLatest = t.IsLatest }));
        if (!Guid.TryParse(account.AccountId, out var ours)) return response;

        // Another provider's ids say nothing of what this one shows.
        var provider = (await services.GetRequiredService<ImportSecrets>().FeedPrintsAsync(ct)).Provider(connection.Provider) + ":";
        var gone = await (from i in db.FeedIds join t in db.Transactions on i.TransactionId equals t.Id
                          where i.AccountId == ours && i.GoneOn != null && i.FeedId.StartsWith(provider)
                          select new { t.Id, t.Date, t.AmountCents, t.Description }).Distinct().OrderByDescending(t => t.Date).ThenBy(t => t.Id).ToListAsync(ct);
        response.Gone.AddRange(gone.Select(t => new BankFeedPayment { TransactionId = t.Id.ToString(), Date = t.Date.ToProto(), AmountCents = t.AmountCents, Description = t.Description }));
        var leftOut = await db.FeedLeftOut.AsNoTracking().Where(l => l.AccountId == ours).OrderByDescending(l => l.Date).ThenBy(l => l.FeedId).ToListAsync(ct);
        response.LeftOut.AddRange(leftOut.DistinctBy(l => l.Payment).Select(l => new BankFeedPayment { FeedId = l.FeedId, Date = l.Date.ToProto(), AmountCents = l.AmountCents, Description = l.Description }));
        var same = await (from i in db.FeedIds join t in db.Transactions on i.TransactionId equals t.Id
                          where i.AccountId == ours && i.SaidDate != null orderby i.SaidDate descending, i.FeedId
                          select new { Id = i, t.Date, t.AmountCents, t.Description }).Take(ShownSame).ToListAsync(ct);
        response.Same.AddRange(same.Select(s => new BankFeedSame
        {
            Payment = new() { FeedId = s.Id.FeedId, Date = s.Id.SaidDate.ToProto(), AmountCents = s.Id.SaidCents!.Value, Description = s.Id.SaidWords },
            TakenFor = new() { TransactionId = s.Id.TransactionId.ToString(), Date = s.Date.ToProto(), AmountCents = s.AmountCents, Description = s.Description },
        }));
        return response;
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<SeparateBankFeedPaymentResponse> SeparateBankFeedPayment(SeparateBankFeedPaymentRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        await current.RequireAsync(ct);
        var ours = await db.FeedAccounts.Where(f => f.Id == id).Select(f => f.AccountId).SingleOrDefaultAsync(ct) ?? throw RpcErrors.Precondition("This account isn’t matched to any here.");
        await services.GetRequiredService<ImportGrpcService>().SeparateAsync(ours, request.FeedId, ct);
        return new();
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<MatchBankFeedAccountResponse> MatchBankFeedAccount(MatchBankFeedAccountRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var read = new Fields();
        var wanted = read.OptionalId("account_id", request.AccountId);
        var today = household.Today();
        var from = read.PastDay("fetch_from", request.FetchFrom, today);
        if (from < today.AddDays(-FeedDays.Most)) read.Wrong("fetch_from", "Choose a day in the last two years.");
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);
        var connection = await ConnectionOfAsync(id, ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // The fetches that wait, then the account, then those at the banks: the order of every write.
        var other = wanted is null ? null : await db.FeedAccounts.Where(f => f.AccountId == wanted && f.Id != id).Select(f => (Guid?)f.Id).SingleOrDefaultAsync(ct);
        var both = new[] { id, other }.OfType<Guid>().Order().ToList();
        await LockDraftsAsync(both, ct);
        var account = wanted is { } one ? (await db.LockAccountAsync(one, ct)).RequireOpen() : null;
        if (account is not null && account.Source != BalanceSource.Transactions) throw RpcErrors.Precondition("This account doesn’t take its balance from its transactions, so nothing can be fetched into it.");
        await db.FeedAccounts.Where(x => both.Contains(x.Id)).OrderBy(x => x.Id).ForNoKeyUpdate().Select(x => x.Id).ToListAsync(ct);
        var feeds = await db.FeedAccounts.Where(f => both.Contains(f.Id)).ToDictionaryAsync(f => f.Id, ct);
        if (!feeds.TryGetValue(id, out var feed)) throw RpcErrors.NotFound("Account at the bank");
        if (feed.Version != request.Version || (account is not null && await db.FeedAccounts.AnyAsync(f => f.AccountId == account.Id && !both.Contains(f.Id), ct))) throw RpcErrors.Stale();
        if (account is not null && !feed.IsOurCurrency) throw RpcErrors.Precondition("This account isn’t in Australian dollars, so it can’t be fetched.");
        if (account is not null && feed.AccountId == account.Id) return new() { Account = await AccountAsync(connection.Id, id, ct) };

        var before = feed.AccountId is { } was ? await db.Accounts.Where(a => a.Id == was).Select(a => a.Name).SingleOrDefaultAsync(ct) : null;
        await DiscardAsync(both, ct);
        var target = account is null ? null : (await TargetsAsync(ct)).Single(t => t.Id == account.Id);
        if (target is { IsLatest: true } && from > target.From) throw RpcErrors.Invalid("fetch_from", $"Choose {target.From.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture)} or earlier, so that no day is passed over.");
        if (other is { } released) await ReleaseAsync(feeds[released], FeedAccountState.LeftOut, ct);
        await ReleaseAsync(feed, FeedAccountState.LeftOut, ct);
        // Before the other takes the account: no account has two.
        await db.SaveChangesAsync(ct);
        if (account is not null) (feed.AccountId, feed.State, feed.FetchFrom) = (account.Id, FeedAccountState.First, from ?? target!.From);
        changes.Record(RecordTypes.BankFeed, connection.Id, account is null ? "left_out" : "matched", [new("name", connection.Name, connection.Name), new("account", before, account?.Name)]);
        await db.SaveChangesAsync(ct);
        if (account is not null) await SoonAsync(connection.Id, ct);
        await transaction.CommitAsync(ct);
        if (account is not null) Wake();
        return new() { Account = await AccountAsync(connection.Id, id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<AnswerBankFeedSignsResponse> AnswerBankFeedSigns(AnswerBankFeedSignsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        var connection = await ConnectionOfAsync(id, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockDraftsAsync([id], ct);
        var feed = await LockMatchedAsync(id, ct);
        // Once payments are in by it, only payments that come the other way round open the question again.
        if (!await db.Imports.AnyAsync(i => i.FeedAccountId == id && i.State == ImportState.Draft, ct)) throw RpcErrors.Precondition("No fetch waits for this any more.");
        var turns = (request.HasAmountsTurned && feed.AmountsTurned is { } amounts && amounts != request.AmountsTurned) || (request.HasBalanceTurned && feed.BalanceTurned is { } balance && balance != request.BalanceTurned);
        if (turns && await HasSavedAsync(id, ct)) throw RpcErrors.Precondition("What is here from this account was read this way round. Take out every fetch of it and start again: before anything is saved it can be turned round.");
        if (request.HasAmountsTurned) feed.AmountsTurned = request.AmountsTurned;
        if (request.HasBalanceTurned) feed.BalanceTurned = request.BalanceTurned;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Account = await AccountAsync(connection.Id, id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<RestartBankFeedAccountResponse> RestartBankFeedAccount(RestartBankFeedAccountRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        var connection = await ConnectionOfAsync(id, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var feed = await LockMatchedAsync(id, ct);
        if (feed.State == FeedAccountState.TakenOut)
        {
            (feed.State, feed.CoveredTo, feed.FetchedAt) = (FeedAccountState.First, null, null);
            changes.Record(RecordTypes.BankFeed, connection.Id, "restarted", [new("name", connection.Name, connection.Name), new("account", null, await db.Accounts.Where(a => a.Id == feed.AccountId).Select(a => a.Name).SingleAsync(ct))]);
            await db.SaveChangesAsync(ct);
            await SoonAsync(connection.Id, ct);
        }

        await transaction.CommitAsync(ct);
        Wake();
        return new() { Account = await AccountAsync(connection.Id, id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<BringBackLeftOutResponse> BringBackLeftOut(BringBackLeftOutRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        await current.RequireAsync(ct);
        var connection = await ConnectionOfAsync(id, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // With this one in it again the rows of a waiting fetch would be other rows than were ticked, so the next begins a new one.
        await DiscardAsync([id], ct);
        var feed = await LockMatchedAsync(id, ct);
        var payment = await db.FeedLeftOut.SingleOrDefaultAsync(l => l.AccountId == feed.AccountId && l.FeedId == request.FeedId, ct) ?? throw RpcErrors.NotFound("Payment");
        // Every id of it: with one of them left it would stay away.
        var its = await db.FeedLeftOut.Where(l => l.AccountId == feed.AccountId && l.Payment == payment.Payment).ToListAsync(ct);
        db.FeedLeftOut.RemoveRange(its);
        var from = its.Min(l => l.Date);
        // The days it is in are asked for again. It is from before what is here whole, so it is shown first.
        if (feed.CoveredTo > from) feed.CoveredTo = from;
        if (feed.FetchFrom > from) feed.FetchFrom = from;
        // What it is among doesn't matter: the page said that somebody sees it before it is saved.
        (feed.FetchedAt, feed.ShowNext) = (null, true);
        changes.Record(RecordTypes.BankFeed, connection.Id, "brought_back",
            [new("name", connection.Name, connection.Name), new("account", null, await db.Accounts.Where(a => a.Id == feed.AccountId).Select(a => a.Name).SingleAsync(ct))]);
        await db.SaveChangesAsync(ct);
        await SoonAsync(connection.Id, ct);
        await transaction.CommitAsync(ct);
        Wake();
        return new();
    }

    /// <summary>What was typed, by the provider's own fields. What is wrong goes by a field's id and never quotes it.</summary>
    private static Dictionary<string, string> Read(IBankFeedProvider provider, IReadOnlyDictionary<string, string> typed)
    {
        var values = provider.Info.Fields.ToDictionary(f => f.Id, f => (typed.TryGetValue(f.Id, out var value) ? value : "").Trim(), StringComparer.Ordinal);
        var tooLong = values.Where(v => v.Value.Length > ValueMax).ToDictionary(v => v.Key, _ => $"Use at most {ValueMax} characters.");
        if (tooLong.Count > 0) throw RpcErrors.Invalid(tooLong);
        var wrong = provider.Wrong(values);
        return wrong.Count == 0 ? values : throw RpcErrors.Invalid(wrong);
    }

    /// <summary>Asks the provider whether what was typed is good, for as long as somebody waits.</summary>
    /// <param name="own">The connection it is for; null for a new one.</param>
    private async Task<(string LimitedBy, bool CanDoMore)> TryAsync(IBankFeedProvider provider, Dictionary<string, string> values, Guid? own, CancellationToken ct)
    {
        var info = provider.Info;
        var key = FeedIds.Print($"{info.Id}:{string.Join('\n', info.Fields.Select(f => values[f.Id]))}");
        using var limit = new CancellationTokenSource(Patience, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        FeedCheck check;
        try
        {
            check = await provider.TestAsync(new(values, new FeedPace(services.GetRequiredService<IServiceScopeFactory>(), time, key, info.BetweenCalls)), either.Token);
        }
        catch (FeedException ex)
        {
            var field = info.Fields.FirstOrDefault(f => f.IsSecret) ?? info.Fields[0];
            throw ex.Trouble switch
            {
                FeedTrouble.KeyRefused => RpcErrors.Invalid(field.Id, $"{info.Name} doesn’t accept this. Copy it again, whole."),
                FeedTrouble.KeyTooWeak => RpcErrors.Invalid(field.Id, $"{info.Name} knows this, but it isn’t allowed to read banks. See what it needs above."),
                FeedTrouble.NotUnderstood or FeedTrouble.NotSupported => RpcErrors.Precondition($"{info.Name} answered in a way Prospera doesn’t know. Nothing was saved."),
                _ => NoAnswer(info),
            };
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw NoAnswer(info);
        }

        var limitedBy = check.LimitedBy is { } whole ? FeedIds.Print($"{info.Id}:{whole}") : key;
        if (await db.FeedConnections.AnyAsync(c => c.LimitedBy == limitedBy && c.Id != own, ct)) throw RpcErrors.Precondition("This is connected already, and would bring the same banks twice.");
        return (limitedBy, check.CanDoMore);

        static RpcException NoAnswer(FeedProviderInfo info) => RpcErrors.Precondition($"{info.Name} isn’t answering now. Nothing was saved. Try again in a few minutes.");
    }

    /// <summary>The most that is listed of what somebody took for the same. The newest are what can still be remembered.</summary>
    private const int ShownSame = 100;

    /// <summary>Whether anything that came of an account at a bank is still in.</summary>
    private Task<bool> HasSavedAsync(Guid id, CancellationToken ct) => db.Imports.AnyAsync(i => i.FeedAccountId == id && i.State == ImportState.Confirmed, ct);

    private void Wake() => services.GetRequiredService<FeedWorker>().Wake();

    /// <summary>A connection's turn, locked: before anything else of it.</summary>
    private async Task<FeedTurnEntity> LockTurnAsync(Guid connection, CancellationToken ct)
    {
        await db.FeedTurns.Where(t => t.ConnectionId == connection).ForUpdate().Select(t => t.ConnectionId).ToListAsync(ct);
        return await db.FeedTurns.SingleOrDefaultAsync(t => t.ConnectionId == connection, ct) ?? throw RpcErrors.NotFound("Connection");
    }

    /// <summary>Has a connection asked with the next round, also when one is at it: that one read before what has just changed.</summary>
    private async Task SoonAsync(Guid connection, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await db.FeedTurns.Where(t => t.ConnectionId == connection && (t.DueAt > now || t.ClaimedBy != null)).ExecuteUpdateAsync(set => set.SetProperty(t => t.DueAt, now), ct);
    }

    private Task LockDraftsAsync(IReadOnlyList<Guid> feeds, CancellationToken ct) =>
        db.Imports.Where(i => i.FeedAccountId != null && feeds.Contains(i.FeedAccountId.Value) && i.State == ImportState.Draft).OrderBy(i => i.Id).ForNoKeyUpdate().Select(i => i.Id).ToListAsync(ct);

    /// <summary>What waits for an account that isn't fetched for any more, or not into the same one.</summary>
    private async Task DiscardAsync(IReadOnlyList<Guid> feeds, CancellationToken ct)
    {
        await LockDraftsAsync(feeds, ct);
        foreach (var draft in await db.Imports.Where(i => i.FeedAccountId != null && feeds.Contains(i.FeedAccountId.Value) && i.State == ImportState.Draft).ToListAsync(ct)) (draft.State, draft.Content) = (ImportState.Discarded, null);
    }

    /// <summary>An account at a bank with the one here, locked in that order's reverse as everywhere.</summary>
    private async Task<FeedAccountEntity> LockMatchedAsync(Guid id, CancellationToken ct)
    {
        var wanted = await db.FeedAccounts.Where(f => f.Id == id).Select(f => f.AccountId).SingleOrDefaultAsync(ct) ?? throw RpcErrors.Precondition("This account isn’t matched to any here.");
        await db.LockAccountAsync(wanted, ct);
        await db.FeedAccounts.Where(x => x.Id == id).ForNoKeyUpdate().Select(x => x.Id).ToListAsync(ct);
        return await db.FeedAccounts.SingleOrDefaultAsync(f => f.Id == id && f.AccountId == wanted, ct) ?? throw RpcErrors.Stale();
    }

    /// <summary>
    /// Lets go of the account here. Which way round the bank writes its amounts stays known, as that is the bank's, unless nothing is in that was read so: then it may only have been a wrong answer.
    /// </summary>
    private async Task ReleaseAsync(FeedAccountEntity feed, FeedAccountState state, CancellationToken ct)
    {
        if (!await HasSavedAsync(feed.Id, ct)) (feed.AmountsTurned, feed.BalanceTurned) = (null, null);
        (feed.AccountId, feed.State, feed.FetchFrom, feed.CoveredTo, feed.SettledAt, feed.FetchedAt, feed.MovedOn) = (null, state, null, null, null, null, null);
        (feed.StopFrom, feed.StopUntil, feed.AgreedTo) = (null, null, null);
        (feed.UnreadAccepted, feed.DoubtedOn, feed.LeapOn, feed.ShowNext, feed.OffSince, feed.OffCount, feed.BalanceCents, feed.BalanceAsOf) = ([], null, null, false, null, 0, null, null);
        if (feed.Trouble != FeedTrouble.AccountGone) feed.Trouble = null;
        await PendingPayments.ForgetAsync(db, [feed.Id], ct);
    }

    /// <summary>An account that can be fetched into, and where its first fetch would begin.</summary>
    /// <param name="FeedAccountId">What fetches into it now.</param>
    /// <param name="IsLatest">A later day would pass some over.</param>
    private sealed record Target(Guid Id, DateOnly From, Guid? FeedAccountId, bool IsLatest);

    /// <summary>By name. One that something else fetches into goes on from how far that has come, with the usual three weeks before it.</summary>
    private async Task<List<Target>> TargetsAsync(CancellationToken ct)
    {
        var today = household.Today();
        var found = await db.Accounts.AsNoTracking().Where(a => a.ClosedOn == null && a.Source == BalanceSource.Transactions).OrderBy(a => a.Name).ThenBy(a => a.Id)
            .Select(a => new
            {
                a.Id, Last = db.Transactions.Where(t => t.AccountId == a.Id && t.ImportId != null && t.Date <= today).Max(t => (DateOnly?)t.Date),
                Feed = db.FeedAccounts.Where(f => f.AccountId == a.Id).Select(f => new { f.Id, f.State, f.CoveredTo, f.FetchFrom, f.StopFrom, f.StopUntil }).FirstOrDefault(),
            }).ToListAsync(ct);
        return found.ConvertAll(a =>
        {
            var begins = a.Feed?.CoveredTo?.AddDays(-FeedDays.LookBack) ?? a.Feed?.FetchFrom;
            // Soon after a long stop the one there is now may still lack some of those days.
            if (a.Feed?.StopUntil >= today && a.Feed.StopFrom < begins) begins = a.Feed.StopFrom;
            return new Target(a.Id, FeedDays.From(true, begins, a.Last, null, today), a.Feed?.Id, begins is not null || a.Last is not null);
        });
    }

    private async Task<FeedConnectionEntity> ConnectionOfAsync(Guid feedAccount, CancellationToken ct) =>
        await (from f in db.FeedAccounts join b in db.FeedBanks on f.BankId equals b.Id join c in db.FeedConnections on b.ConnectionId equals c.Id where f.Id == feedAccount select c).AsNoTracking().SingleOrDefaultAsync(ct)
            ?? throw RpcErrors.NotFound("Account at the bank");

    private async Task<BankFeed> OneAsync(Guid id, CancellationToken ct) => (await ReadAsync(id, ct)) is [var only] ? only : throw RpcErrors.NotFound("Connection");

    private async Task<BankFeedAccount> AccountAsync(Guid connection, Guid id, CancellationToken ct) => (await OneAsync(connection, ct)).Banks.SelectMany(b => b.Accounts).First(a => a.Id == id.ToString());

    private async Task<List<BankFeed>> ReadAsync(Guid? only, CancellationToken ct)
    {
        var connections = await db.FeedConnections.AsNoTracking().Where(c => only == null || c.Id == only).OrderBy(c => c.AddedAt).ThenBy(c => c.Id).ToListAsync(ct);
        if (connections.Count == 0) return [];
        var ids = connections.ConvertAll(c => c.Id);
        var turns = await db.FeedTurns.AsNoTracking().Where(t => ids.Contains(t.ConnectionId)).ToDictionaryAsync(t => t.ConnectionId, ct);
        var banks = (await db.FeedBanks.AsNoTracking().Where(b => ids.Contains(b.ConnectionId)).OrderBy(b => b.Name).ThenBy(b => b.Id).ToListAsync(ct)).ToLookup(b => b.ConnectionId);
        var bankIds = banks.SelectMany(b => b).Select(b => b.Id).ToList();
        var accounts = (await db.FeedAccounts.AsNoTracking().Where(a => bankIds.Contains(a.BankId)).OrderBy(a => a.Name).ThenBy(a => a.Id).ToListAsync(ct)).ToLookup(a => a.BankId);
        var waiting = (await db.Imports.Where(i => i.FeedAccountId != null && i.State == ImportState.Draft).Select(i => new { Feed = i.FeedAccountId!.Value, i.Id }).ToListAsync(ct)).ToLookup(i => i.Feed, i => i.Id);
        var suggest = accounts.Any(b => b.Any(a => a.State == FeedAccountState.New)) ? await SuggestionsAsync(ct) : null;
        var (now, feeds) = (time.GetUtcNow(), new List<BankFeed>());
        foreach (var c in connections)
        {
            var (info, turn) = (providers.Find(c.Provider)?.Info, turns.GetValueOrDefault(c.Id));
            var feed = new BankFeed
            {
                Id = c.Id.ToString(), Provider = c.Provider, ProviderName = info?.Name ?? "", Name = c.Name, AddedBy = c.AddedBy?.ToString() ?? "", AddedAt = c.AddedAt.ToTimestamp(),
                IsPaused = c.IsPaused, Trouble = ToMessage(info is null ? FeedTrouble.NotSupported : c.Trouble), CanDoMore = c.CanDoMore, AnsweredAt = c.AnsweredAt?.ToTimestamp(), Site = info?.Site.AbsoluteUri ?? "",
                IsBusy = turn is not null && !c.IsPaused && c.Trouble?.NeedsKey() != true && (turn.ClaimedUntil > now || turn.DueAt <= now), NextAt = turn is null ? null : FeedTimes.Due(turn, c.IsPaused, now, zones.Home, settings.Get(ProsperaSettings.FeedsAt)).ToTimestamp(),
            };
            foreach (var b in banks[c.Id])
            {
                var bank = new BankFeedBank { Id = b.Id.ToString(), Name = b.Name ?? "", Trouble = ToMessage(b.Trouble), FixAddress = b.FixAt ?? "" };
                if (b.ApprovedUntil is { } until) bank.ApprovedUntil = DateOnly.FromDateTime(household.Local(until)).ToProto();
                foreach (var a in accounts[b.Id]) bank.Accounts.Add(await ToMessageAsync(a, waiting[a.Id], suggest, ct));
                feed.Banks.Add(bank);
            }

            feeds.Add(feed);
        }

        return feeds;
    }

    private async Task<BankFeedAccount> ToMessageAsync(FeedAccountEntity a, IEnumerable<Guid> waiting, Suggesting? suggest, CancellationToken ct)
    {
        var message = new BankFeedAccount
        {
            Id = a.Id.ToString(), Name = a.Name ?? "", LastFour = a.LastFour ?? "", Kind = a.Kind ?? AccountKind.Unspecified, IsOurCurrency = a.IsOurCurrency, IsThere = a.IsThere, AccountId = a.AccountId?.ToString() ?? "",
            State = a.State switch
            {
                FeedAccountState.New => BankFeedAccountState.New,
                FeedAccountState.LeftOut => BankFeedAccountState.LeftOut,
                FeedAccountState.First when a.AccountId is not null => BankFeedAccountState.First,
                FeedAccountState.On when a.AccountId is not null => BankFeedAccountState.On,
                FeedAccountState.TakenOut when a.AccountId is not null => BankFeedAccountState.TakenOut,
                // The account it was is deleted.
                _ => BankFeedAccountState.New,
            },
            Trouble = ToMessage(a.Trouble), CoveredTo = a.CoveredTo.ToProto(), FetchedAt = a.FetchedAt?.ToTimestamp(), WaitingImportId = waiting.Select(w => w.ToString()).FirstOrDefault() ?? "", Version = a.Version,
        };
        if (a is { State: FeedAccountState.First, AccountId: not null, FetchFrom: { } begins }) message.FetchFrom = begins.ToProto();
        if (a is { State: FeedAccountState.On, AccountId: not null, CoveredTo: { } covered })
        {
            var next = a.NextFrom(null, household.Today());
            if (next < covered.AddDays(-FeedDays.LookBack)) message.LooksFrom = next.ToProto();
        }

        message.HasUnread = a.UnreadAccepted.Length > 0;
        message.HasNoBalance = a is { State: FeedAccountState.On, FetchedAt: not null, BalanceCents: null };
        if (a is { OffSince: { } since, BalanceCents: { } bank, AccountId: { } ours })
        {
            var on = DateOnly.FromDateTime(household.Local(a.BalanceAsOf ?? a.FetchedAt ?? time.GetUtcNow()));
            var here = (await balances.DetailAsync(db.Accounts.Where(o => o.Id == ours), on, ct)).GetValueOrDefault(ours)?.Cents;
            var says = a.BalanceTurned == true ? -bank : bank;
            // Somebody may have put it right since.
            if (here is { } cents && cents != says)
            {
                (message.OffSince, message.OffCount, message.BankBalanceCents, message.HereCents) = (since.ToProto(), a.OffCount, says, cents);
                // A payment here since then has changed it as well.
                if (a is { SameSince: { } same } && a.SameCents == cents - says) (message.SameSince, message.SameCount) = (same.ToProto(), a.SameCount);
                message.CanTakeBalance = a.State == FeedAccountState.On && a.FetchedAt is not null && a.SettledAt == a.FetchedAt && !waiting.Any();
                // As FeedContent.Closing has it.
                // The bank most likely counts them, so nothing is out and there is nothing to correct.
                if ((await pending.ReadAsync(ours, ct)) is [{ AfterCents: not null } ways] && ways.Rows.Sum(r => r.Cents) == says - cents) (message.PendingCents, message.CanTakeBalance) = (says - cents, false);
                if (message.CanTakeBalance && a.BalanceAsOf is not null && a.UnreadAccepted.Length == 0 && !await db.Transactions.AnyAsync(t => t.AccountId == ours && t.Date >= on, ct)) message.ClosingOn = on.AddDays(-1).ToProto();
            }
        }

        if (message.State == BankFeedAccountState.New && a is { IsOurCurrency: true, IsThere: true } && suggest?.For(a) is var (target, reason))
        {
            (message.SuggestedAccountId, message.SuggestedBy, message.FetchFrom, message.IsCarriedOn) = (target.Id.ToString(), reason, target.From.ToProto(), target.FeedAccountId is not null);
        }

        return message;
    }

    private async Task<Suggesting> SuggestionsAsync(CancellationToken ct) => new(await TargetsAsync(ct),
        await db.Accounts.AsNoTracking().Select(a => new MatchAccount(a.Id, a.Name, a.LastFour, a.Kind, a.ClosedOn == null && a.Source == BalanceSource.Transactions)).ToListAsync(ct),
        // Only those made with the key there is now: against another key's every number reads as another account's.
        await services.GetRequiredService<ImportSecrets>().NumbersAsync(ct));

    /// <summary>Which account here one at a bank seems to be, by the rules a bank file is matched by, and else by its name.</summary>
    private sealed record Suggesting(IReadOnlyList<Target> Targets, IReadOnlyList<MatchAccount> Accounts, IReadOnlyList<AccountNumberEntity> Numbers)
    {
        public (Target Target, FeedSuggestionReason Reason)? For(FeedAccountEntity at)
        {
            var file = new MatchFile(at.NumberPrint, at.BsbPrint, at.LastFour, at.Kind, false);
            var matched = AccountMatcher.Match(file, Accounts, Numbers);
            if (matched.AccountId is { } found) return With(found, matched.How == ImportAccountMatch.Certain ? FeedSuggestionReason.Number : FeedSuggestionReason.LastFour);
            var named = Accounts.Where(a => a.CanImport && a.Name.Equals(at.Name, StringComparison.OrdinalIgnoreCase) && AccountMatcher.Mismatch(file, a, Numbers).Length == 0).ToList();
            return named is [var only] ? With(only.Id, FeedSuggestionReason.Name) : null;
        }

        private (Target, FeedSuggestionReason)? With(Guid id, FeedSuggestionReason reason) => Targets.FirstOrDefault(t => t.Id == id) is { } target ? (target, reason) : null;
    }

    private static BankFeedTrouble ToMessage(FeedTrouble? trouble) => trouble switch
    {
        null => BankFeedTrouble.Unspecified,
        FeedTrouble.KeyRefused => BankFeedTrouble.KeyRefused,
        FeedTrouble.KeyTooWeak => BankFeedTrouble.KeyTooWeak,
        FeedTrouble.KeyLost => BankFeedTrouble.KeyLost,
        FeedTrouble.ApprovalNeeded => BankFeedTrouble.ApprovalNeeded,
        FeedTrouble.AccountGone => BankFeedTrouble.Gone,
        FeedTrouble.TryLater => BankFeedTrouble.TryLater,
        FeedTrouble.NotSupported => BankFeedTrouble.NotSupported,
        _ => BankFeedTrouble.NotUnderstood,
    };

    private RecordedField[] Describe(FeedConnectionEntity c) => [new("name", c.Name), new("provider", providers.Find(c.Provider)?.Info.Name ?? c.Provider)];
}
