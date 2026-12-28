using System.Net;
using System.Text;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>A broker's report from upload to taking it out again, where today is Monday 28 December 2026. Every row of it is invented.</summary>
public sealed class ShareReportTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private const long Unit = 100_000_000, Dollar = 1_000_000;
    private const string Root = "/prospera/v1/share-reports", Entries = "/prospera/v1/holdings/entries";
    private readonly ProsperaFactory host = fixture.OnNewDatabase(new(2026, 12, 28));
    private Household home = null!;
    private HttpClient browser = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] Sample => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Holdings", "Samples", "nabtrade-invented.xls"));

    /// <summary>The same report, with a word for its sale that Prospera doesn't know. It is as long, so nothing else in the file moves.</summary>
    private static byte[] WithUnknownWord
    {
        get
        {
            var content = Sample;
            var at = content.AsSpan().IndexOf("Sell"u8);
            Assert.True(at > 0);
            "Exit"u8.CopyTo(content.AsSpan(at));
            return content;
        }
    }

    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    private Task<Account> AddAccountAsync(string name = "Index funds")
    {
        var request = home.NewJointAccount(AccountKind.Shares);
        (request.Name, request.Source, request.OpeningDate) = (name, BalanceSource.Holdings, null);
        return home.AddAsync(request);
    }

    private Task<ShareReport> StartAsync(byte[]? content = null) => home.PostAsync<ShareReport>(Root, new StartShareReportRequest { FileName = "nabtrade.xls", Content = ByteString.CopyFrom(content ?? Sample) });

    private Task<GetShareReportResponse> ReadAsync(ShareReport report) => home.GetAsync<GetShareReportResponse>($"{Root}/{report.Id}");

    private static ConfirmShareReportRequest All(GetShareReportResponse found) => new()
    {
        Id = found.Report.Id, Version = found.Report.Version, PlanToken = found.Plan.PlanToken, Codes = { found.Plan.Shares.Where(s => s.CanComeIn).Select(s => s.Code) },
        AgreedCodes = { found.Plan.Shares.Where(s => s.NeedsYes).Select(s => s.Code) },
    };

    private Task<ShareReport> ConfirmAsync(ConfirmShareReportRequest request) => home.PostAsync<ShareReport>($"{Root}/{request.Id}:confirm", request);

    private async Task<ShareReport> BringInAsync() => await ConfirmAsync(All(await ReadAsync(await StartAsync())));

    private Task<ShareReport> UndoAsync(ShareReport report) => home.PostAsync<ShareReport>($"{Root}/{report.Id}:undo", new UndoShareReportRequest());

    private async Task<IReadOnlyList<HoldingEntry>> EntriesAsync() => (await home.GetAsync<ListEntriesResponse>(Entries)).Entries;

    private async Task<Dictionary<string, Security>> SecuritiesAsync() => (await home.GetAsync<ListSecuritiesResponse>("/prospera/v1/securities")).Securities.ToDictionary(s => s.Code);

    private async Task<Dictionary<string, long>> UnitsAsync() =>
        (await home.GetAsync<ListHoldingsResponse>("/prospera/v1/holdings")).Holdings.ToDictionary(h => h.Security.Code, h => h.UnitsE8);

    [Fact]
    public async Task A_report_comes_in_once_and_the_same_one_again_adds_nothing()
    {
        var account = await AddAccountAsync();
        var draft = await StartAsync();
        Assert.Equal((account.Id, ImportState.Draft), (draft.AccountId, draft.State));
        var found = await ReadAsync(draft);
        Assert.Equal((2, 1, 0), (found.Plan.ElsewhereCount, found.Plan.IncomeCount, found.Plan.Unreadable.Count));
        Assert.All(found.Plan.Shares, s => Assert.Equal((true, false, 0L), (s.CanComeIn, s.NeedsYes, s.OutByE8)));
        Assert.Empty(await EntriesAsync());

        var done = await ConfirmAsync(All(found));
        Assert.Equal((ImportState.Confirmed, 3), (done.State, done.SecurityCount));
        Assert.Equal(done.EntryCount, (await EntriesAsync()).Count);
        Assert.Equal(new Dictionary<string, long> { ["KSM"] = 150 * Unit, ["WBI"] = 80 * Unit + Unit / 2, ["OGB"] = 200 * Unit }, await UnitsAsync());
        // The second of a double click.
        Assert.Equal(done, await ConfirmAsync(All(found)));

        var again = await ReadAsync(await StartAsync());
        Assert.All(again.Plan.Shares, s => Assert.Equal((false, 0, 0), (s.CanComeIn, s.Entries.Count, s.Prices.Count)));
        await home.PostRawAsync($"{Root}/{again.Report.Id}:confirm", All(again)).AssertRefusedAsync(StatusCode.InvalidArgument);
        Assert.Equal(done.EntryCount, (await EntriesAsync()).Count);
    }

    [Fact]
    public async Task What_is_left_out_stays_out()
    {
        await AddAccountAsync();
        var request = All(await ReadAsync(await StartAsync()));
        request.Codes.Remove("OGB");
        Assert.Equal(2, (await ConfirmAsync(request)).SecurityCount);
        Assert.Equal(["KSM", "WBI"], (await SecuritiesAsync()).Keys.Order());
    }

    [Fact]
    public async Task An_unknown_word_is_asked_about_and_remembered()
    {
        await AddAccountAsync();
        var found = await ReadAsync(await StartAsync(WithUnknownWord));
        var word = Assert.Single(found.Plan.Words);
        Assert.Equal(("Exit", false, 1), (word.Word, word.IsAnswered, word.RowCount));
        var kestrel = found.Plan.Shares.Single(s => s.Code == "KSM");
        Assert.Equal((false, "Exit"), (kestrel.CanComeIn, Assert.Single(kestrel.UnknownWords)));
        var all = All(found);
        all.Codes.Add("KSM");
        await home.PostRawAsync($"{Root}/{found.Report.Id}:confirm", all).AssertRefusedAsync(StatusCode.InvalidArgument);

        var words = $"{Root}/{found.Report.Id}/words";
        await home.PutRawAsync(words, Said("Exeunt", HoldingEntryKind.Sell)).AssertRefusedAsync(StatusCode.InvalidArgument);
        await home.PutRawAsync(words, Said("Exit", HoldingEntryKind.Dividend)).AssertRefusedAsync(StatusCode.InvalidArgument);
        await home.PutAsync<SetMovementWordsResponse>(words, Said("exit", HoldingEntryKind.Sell));
        // What was agreed to before is no longer what would be done.
        await home.PostRawAsync($"{Root}/{found.Report.Id}:confirm", All(found)).AssertRefusedAsync(StatusCode.Aborted);
        await ConfirmAsync(All(await ReadAsync(found.Report)));
        Assert.Equal(150 * Unit, (await UnitsAsync())["KSM"]);

        var next = (await ReadAsync(await StartAsync(WithUnknownWord))).Plan;
        Assert.Equal((true, HoldingEntryKind.Sell), (Assert.Single(next.Words).IsAnswered, next.Words[0].Kind));
        Assert.All(next.Shares, s => Assert.Empty(s.UnknownWords));

        SetMovementWordsRequest Said(string text, HoldingEntryKind kind) => new() { Id = found.Report.Id, Version = found.Report.Version, Answers = { new MovementWordAnswer { Word = text, Kind = kind } } };
    }

    [Fact]
    public async Task Undo_takes_out_only_its_own_and_what_was_changed_since_stays()
    {
        var account = await AddAccountAsync();
        var typed = await home.PostAsync<HoldingEntry>(Entries, new CreateEntryRequest
        {
            AccountId = account.Id, NewSecurity = new() { Code = "TSAU1", Name = "Tallow Street fund", Exchange = SecurityExchange.Asx, Kind = SecurityKind.Etf }, Kind = HoldingEntryKind.Buy, Date = Day(2026, 11, 2), UnitsE8 = 10 * Unit, AmountCents = 1_000_00,
        });
        var report = await BringInAsync();
        var securities = await SecuritiesAsync();
        // One entry changed, and a price of the person's own on another.
        var buy = (await EntriesAsync()).Single(e => e.SecurityId == securities["KSM"].Id && e.Kind == HoldingEntryKind.Buy);
        await home.PutAsync<HoldingEntry>($"{Entries}/{buy.Id}", new UpdateEntryRequest { Id = buy.Id, Version = buy.Version, Date = buy.Date, UnitsE8 = buy.UnitsE8, AmountCents = buy.AmountCents + 100, BrokerageCents = buy.BrokerageCents, Reference = buy.Reference });
        await home.PutAsync<SecurityPrice>($"/prospera/v1/securities/{securities["OGB"].Id}/prices", new RecordPriceRequest { Date = Day(2026, 12, 27), PriceMicros = 3 * Dollar });

        var removal = (await ReadAsync(report)).Removal;
        Assert.Equal((report.EntryCount - 1, 1, 0), (removal.EntryCount, removal.ChangedCount, removal.Blocks.Count));
        var undone = await UndoAsync(report);
        Assert.Equal((ImportState.Undone, 1), (undone.State, undone.KeptCount));
        Assert.Equal(new[] { typed.Id, buy.Id }.Order(), (await EntriesAsync()).Select(e => e.Id).Order());
        Assert.Equal(["KSM", "OGB", "TSAU1"], (await SecuritiesAsync()).Keys.Order());
        Assert.Equal(undone, await UndoAsync(report));

        // It can come in again.
        Assert.True((await ReadAsync(await StartAsync())).Plan.Shares.Single(s => s.Code == "WBI").CanComeIn);
    }

    /// <summary>The same report with another bank's shares in place of OGB, and so without OGB.</summary>
    private static byte[] Later => With("OGB.ASX", "NEW.ASX");

    /// <summary>The same report with one text in place of another that is as long, wherever it is.</summary>
    private static byte[] With(string from, string to)
    {
        var (content, old, now) = (Sample, Encoding.ASCII.GetBytes(from), Encoding.ASCII.GetBytes(to));
        Assert.Equal(old.Length, now.Length);
        Assert.True(content.AsSpan().IndexOf(old) > 0);
        for (var at = content.AsSpan().IndexOf(old); at >= 0; at = content.AsSpan().IndexOf(old)) now.CopyTo(content.AsSpan(at));
        return content;
    }

    /// <summary>The sample, and after it one that has KSM and WBI too, and NEW in place of OGB.</summary>
    private async Task<(ShareReport First, ShareReport Second)> BringInTwoAsync()
    {
        var first = await BringInAsync();
        var second = await ReadAsync(await StartAsync(Later));
        Assert.Equal(["NEW"], second.Plan.Shares.Where(s => s.CanComeIn).Select(s => s.Code));
        return (first, await ConfirmAsync(All(second)));
    }

    [Fact]
    public async Task What_a_later_report_lacks_is_listed_and_a_new_code_for_it_needs_a_yes()
    {
        await AddAccountAsync();
        await BringInAsync();
        var bank = (await SecuritiesAsync())["OGB"];
        var found = await ReadAsync(await StartAsync(Later));
        var missing = Assert.Single(found.Plan.HeldNotInReport);
        Assert.Equal((bank.Id, "OGB", 200 * Unit), (missing.SecurityId, missing.Code, missing.UnitsE8));
        var share = found.Plan.Shares.Single(s => s.Code == "NEW");
        Assert.Equal((true, "OGB"), (share.NeedsYes, Assert.Single(share.MayHaveBeen)));

        var request = new ConfirmShareReportRequest(All(found));
        request.AgreedCodes.Clear();
        await home.PostRawAsync($"{Root}/{request.Id}:confirm", request).AssertRefusedAsync(StatusCode.InvalidArgument);
        Assert.False((await SecuritiesAsync()).ContainsKey("NEW"));

        // The page says so too, and once the code is changed there is nothing left to ask.
        var html = await browser.ReadPageAsync($"/prospera/import/shares/{found.Report.Id}");
        Assert.Contains("Held here, but not in the report", html, StringComparison.Ordinal);
        Assert.Contains("name=\"agreed_codes\" value=\"NEW\"", html, StringComparison.Ordinal);
        await home.PutAsync<Security>($"/prospera/v1/securities/{bank.Id}", new UpdateSecurityRequest { Id = bank.Id, Version = bank.Version, Exchange = bank.Exchange, Code = "NEW", Name = bank.Name, Kind = bank.Kind });
        var after = await ReadAsync(found.Report);
        Assert.Empty(after.Plan.HeldNotInReport);
        Assert.All(after.Plan.Shares, s => Assert.Equal((0, false), (s.Entries.Count, s.NeedsYes)));
    }

    [Fact]
    public async Task What_was_agreed_to_is_in_the_record_of_changes()
    {
        await AddAccountAsync();
        await BringInTwoAsync();
        Assert.Contains("Brought in after a closer look", Pages.Words(await browser.ReadPageAsync("/prospera/changes?what=shares")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_nabtrade_account_goes_into_a_shares_account_only_when_somebody_says_so()
    {
        var hers = await AddAccountAsync();
        var first = await BringInAsync();
        var others = With("NT0000001", "NT0000002");
        // The only account there is, and it isn't taken.
        var draft = await StartAsync(others);
        Assert.Equal("", draft.AccountId);
        var chosen = await home.PutAsync<ShareReport>($"{Root}/{draft.Id}/account", new SetShareReportAccountRequest { Id = draft.Id, Version = draft.Version, AccountId = hers.Id });
        var found = await ReadAsync(chosen);
        Assert.True(found.Plan.IsOtherBrokerAccount);
        // OGB's price aside there is nothing new, so one is made: a trade is taken out first.
        var sale = (await EntriesAsync()).First(e => e.Kind == HoldingEntryKind.Sell);
        using (await home.DeleteRawAsync($"{Entries}/{sale.Id}")) { }
        var request = All(await ReadAsync(chosen));
        await home.PostRawAsync($"{Root}/{draft.Id}:confirm", request).AssertRefusedAsync(StatusCode.InvalidArgument);
        Assert.Contains("name=\"is_right_account\"", await browser.ReadPageAsync($"/prospera/import/shares/{draft.Id}"), StringComparison.Ordinal);
        await home.PostAsync<DiscardShareReportResponse>($"{Root}/{draft.Id}:discard", new DiscardShareReportRequest());

        // Only prints are kept, and only of what is held or was brought in.
        var numbers = await fixture.WithDatabaseAsync(db => db.ShareReportNumbers.AsNoTracking().ToListAsync(Ct), host);
        var number = Assert.Single(numbers);
        Assert.Equal((Guid.Parse(first.Id), 64), (number.ShareReportId, number.NumberPrint.Length));

        // With an account of its own each finds its way.
        var his = await AddAccountAsync("Other shares");
        draft = await StartAsync(others);
        Assert.Equal("", draft.AccountId);
        draft = await home.PutAsync<ShareReport>($"{Root}/{draft.Id}/account", new SetShareReportAccountRequest { Id = draft.Id, Version = draft.Version, AccountId = his.Id });
        found = await ReadAsync(draft);
        Assert.False(found.Plan.IsOtherBrokerAccount);
        await ConfirmAsync(All(found));
        Assert.Equal(his.Id, (await StartAsync(others)).AccountId);
        Assert.Equal(hers.Id, (await StartAsync()).AccountId);
        // Taken out, it says nothing any more.
        await UndoAsync(first);
        Assert.Equal("", (await StartAsync()).AccountId);
    }

    [Fact]
    public async Task A_price_far_from_the_last_comes_in_when_somebody_says_it_is_right()
    {
        var account = await AddAccountAsync();
        var bank = (await home.PostAsync<HoldingEntry>(Entries, new CreateEntryRequest
        {
            AccountId = account.Id, NewSecurity = new() { Code = "OGB", Name = "Old Gum Bank", Exchange = SecurityExchange.Asx, Kind = SecurityKind.Share }, Kind = HoldingEntryKind.Buy, Date = Day(2026, 11, 2), UnitsE8 = 200 * Unit, AmountCents = 2_000_00,
        })).SecurityId;
        var found = await ReadAsync(await StartAsync());
        var share = found.Plan.Shares.Single(s => s.Code == "OGB");
        Assert.Equal((false, true, 3_005_000L), (share.CanComeIn, share.CanTakeFarPrice, share.FarPrice.PriceMicros));

        var page = $"/prospera/import/shares/{found.Report.Id}";
        using var confirmed = await browser.SendFormAsync(page, page + "/confirm", ("price_codes", "OGB"));
        Assert.Equal(page, confirmed.Headers.Location?.OriginalString);
        Assert.Equal(3_005_000, Assert.Single((await home.GetAsync<ListPricesResponse>($"/prospera/v1/securities/{bank}/prices")).Prices).PriceMicros);
        var report = (await ReadAsync(found.Report)).Report;
        Assert.Equal((0, 1), (report.EntryCount, report.PriceCount));
    }

    [Fact]
    public async Task A_shares_account_kept_by_its_value_is_pointed_out()
    {
        await AddAccountAsync();
        var draft = await StartAsync();
        const string twice = "is a shares account kept by its recorded value";
        Assert.DoesNotContain(twice, await browser.ReadPageAsync($"/prospera/import/shares/{draft.Id}"), StringComparison.Ordinal);
        var request = home.NewJointAccount(AccountKind.Shares);
        (request.Name, request.Source) = ("Old shares", BalanceSource.Values);
        await home.AddAsync(request);
        Assert.Contains("Old shares " + twice, await browser.ReadPageAsync($"/prospera/import/shares/{draft.Id}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_first_of_two_reports_that_overlap_leaves_what_the_second_has()
    {
        await AddAccountAsync();
        var (first, second) = await BringInTwoAsync();
        var bank = (await EntriesAsync()).Count - first.EntryCount;
        Assert.Equal(bank, second.EntryCount);

        // Only OGB is the first one's alone.
        var removal = (await ReadAsync(first)).Removal;
        Assert.Equal((1, first.EntryCount - 1, 0), (removal.EntryCount, removal.HandedCount, removal.ChangedCount));
        var undone = await UndoAsync(first);
        Assert.Equal(first.EntryCount - 1, undone.KeptCount);
        Assert.Equal(new Dictionary<string, long> { ["KSM"] = 150 * Unit, ["WBI"] = 80 * Unit + Unit / 2, ["NEW"] = 200 * Unit }, await UnitsAsync());

        // They are the second one's now, and go with it.
        var heir = await ReadAsync(second);
        Assert.Equal((second.EntryCount + first.EntryCount - 1, 0), (heir.Removal.EntryCount, heir.Removal.ChangedCount));
        Assert.Equal(heir.Removal.EntryCount, heir.Report.EntryCount);
        await UndoAsync(second);
        Assert.Empty(await EntriesAsync());
        Assert.Empty(await SecuritiesAsync());
    }

    [Fact]
    public async Task The_second_of_two_reports_that_overlap_takes_only_its_own()
    {
        await AddAccountAsync();
        var (first, second) = await BringInTwoAsync();
        await UndoAsync(second);
        Assert.Equal(new Dictionary<string, long> { ["KSM"] = 150 * Unit, ["WBI"] = 80 * Unit + Unit / 2, ["OGB"] = 200 * Unit }, await UnitsAsync());
        Assert.Equal((first.EntryCount, 0), ((await ReadAsync(first)).Removal.EntryCount, (await ReadAsync(first)).Removal.HandedCount));
        await UndoAsync(first);
        Assert.Empty(await SecuritiesAsync());
    }

    [Fact]
    public async Task A_price_that_values_another_account_stays()
    {
        await AddAccountAsync();
        var report = await BringInAsync();
        var bank = (await SecuritiesAsync())["OGB"];
        var other = await AddAccountAsync("Other shares");
        await home.PostAsync<HoldingEntry>(Entries, new CreateEntryRequest { AccountId = other.Id, SecurityId = bank.Id, Kind = HoldingEntryKind.Buy, Date = Day(2026, 12, 1), UnitsE8 = 100 * Unit, AmountCents = 250_00 });
        // 100 at the report's $3.005.
        Assert.Equal(300_50, (await home.AccountAsync(other.Id)).BalanceCents);
        await UndoAsync(report);
        Assert.Equal(300_50, (await home.AccountAsync(other.Id)).BalanceCents);
        Assert.Equal(["OGB"], (await SecuritiesAsync()).Keys);
    }

    [Fact]
    public async Task Typing_the_same_price_makes_it_the_persons()
    {
        await AddAccountAsync();
        var report = await BringInAsync();
        var bank = (await SecuritiesAsync())["OGB"];
        await home.PutAsync<SecurityPrice>($"/prospera/v1/securities/{bank.Id}/prices", new RecordPriceRequest { Date = Day(2026, 12, 24), PriceMicros = 3_005_000 });
        await UndoAsync(report);
        Assert.Equal(["OGB"], (await SecuritiesAsync()).Keys);
    }

    [Fact]
    public async Task Confirmed_twice_at_once_it_comes_in_once()
    {
        await AddAccountAsync();
        var request = All(await ReadAsync(await StartAsync()));
        var both = await Task.WhenAll(ConfirmAsync(request), ConfirmAsync(request));
        Assert.Equal(both[0], both[1]);
        Assert.Equal(both[0].EntryCount, (await EntriesAsync()).Count);

        // Two drafts of one file: the second to be saved was planned without the first.
        await UndoAsync(both[0]);
        var (one, two) = (All(await ReadAsync(await StartAsync())), All(await ReadAsync(await StartAsync())));
        var sent = await Task.WhenAll(home.PostRawAsync($"{Root}/{one.Id}:confirm", one), home.PostRawAsync($"{Root}/{two.Id}:confirm", two));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], sent.Select(s => s.StatusCode).Order());
        foreach (var response in sent) response.Dispose();
        Assert.Equal(both[0].EntryCount, (await EntriesAsync()).Count);
    }

    [Fact]
    public async Task Undone_as_a_sale_is_entered_only_one_of_them_is_done()
    {
        var account = await AddAccountAsync();
        var report = await BringInAsync();
        var sale = new CreateEntryRequest { AccountId = account.Id, SecurityId = (await SecuritiesAsync())["OGB"].Id, Kind = HoldingEntryKind.Sell, Date = Day(2026, 12, 28), UnitsE8 = 50 * Unit, AmountCents = 150_00 };
        using var undone = home.PostRawAsync($"{Root}/{report.Id}:undo", new UndoShareReportRequest());
        using var sold = home.PostRawAsync(Entries, sale);
        await Task.WhenAll(undone, sold);
        using var first = await undone;
        using var second = await sold;
        Assert.NotEqual(first.IsSuccessStatusCode, second.IsSuccessStatusCode);
        Assert.Equal(first.IsSuccessStatusCode ? 0 : report.EntryCount + 1, (await EntriesAsync()).Count);
    }

    [Fact]
    public async Task Undo_waits_until_a_closed_account_is_open_again()
    {
        var account = await AddAccountAsync();
        var report = await BringInAsync();
        foreach (var (code, units) in await UnitsAsync())
        {
            await home.PostAsync<HoldingEntry>(Entries, new CreateEntryRequest { AccountId = account.Id, SecurityId = (await SecuritiesAsync())[code].Id, Kind = HoldingEntryKind.Sell, Date = Day(2026, 12, 28), UnitsE8 = units, AmountCents = 100_00 });
        }

        await home.CloseAsync(await home.AccountAsync(account.Id));
        await home.PostRawAsync($"{Root}/{report.Id}:undo", new UndoShareReportRequest()).AssertRefusedAsync(StatusCode.FailedPrecondition);
        Assert.Equal(report.EntryCount + 3, (await EntriesAsync()).Count);
        Assert.Equal(ImportState.Confirmed, (await ReadAsync(report)).Report.State);
    }

    [Fact]
    public async Task Undo_is_refused_when_a_later_sale_needs_the_units()
    {
        var account = await AddAccountAsync();
        var report = await BringInAsync();
        var bank = (await SecuritiesAsync())["OGB"];
        var sale = await home.PostAsync<HoldingEntry>(Entries, new CreateEntryRequest { AccountId = account.Id, SecurityId = bank.Id, Kind = HoldingEntryKind.Sell, Date = Day(2026, 12, 28), UnitsE8 = 50 * Unit, AmountCents = 150_00 });
        var before = await EntriesAsync();

        var block = Assert.Single((await ReadAsync(report)).Removal.Blocks);
        Assert.Equal(("OGB", ShareReportProblem.TooFewUnits), (block.Code, block.Problem));
        await home.PostRawAsync($"{Root}/{report.Id}:undo", new UndoShareReportRequest()).AssertRefusedAsync(StatusCode.FailedPrecondition);
        Assert.Equal(before, await EntriesAsync());

        using (await home.DeleteRawAsync($"{Entries}/{sale.Id}")) { }
        await UndoAsync(report);
        Assert.Empty(await EntriesAsync());
        Assert.Empty(await SecuritiesAsync());
    }

    [Fact]
    public async Task An_older_version_or_plan_is_refused()
    {
        var (first, second) = (await AddAccountAsync(), await AddAccountAsync("Other shares"));
        var draft = await StartAsync();
        // With two there is nothing to go by.
        Assert.Equal("", draft.AccountId);
        Assert.Empty((await ReadAsync(draft)).Plan.Shares);
        var chosen = await ChooseAsync(first, draft.Version);
        await home.PutRawAsync($"{Root}/{draft.Id}/account", new SetShareReportAccountRequest { Id = draft.Id, Version = draft.Version, AccountId = second.Id }).AssertRefusedAsync(StatusCode.Aborted);
        var looked = All(await ReadAsync(chosen));

        var moved = await ChooseAsync(second, chosen.Version);
        await home.PostRawAsync($"{Root}/{draft.Id}:confirm", looked).AssertRefusedAsync(StatusCode.Aborted);
        looked.Version = moved.Version;
        await home.PostRawAsync($"{Root}/{draft.Id}:confirm", looked).AssertRefusedAsync(StatusCode.Aborted);
        Assert.Empty(await EntriesAsync());

        // Only an account that goes by what it holds.
        var everyday = await home.AddAsync();
        await home.PutRawAsync($"{Root}/{draft.Id}/account", new SetShareReportAccountRequest { Id = draft.Id, Version = moved.Version, AccountId = everyday.Id }).AssertRefusedAsync(StatusCode.FailedPrecondition);

        Task<ShareReport> ChooseAsync(Account account, uint version) => home.PutAsync<ShareReport>($"{Root}/{draft.Id}/account", new SetShareReportAccountRequest { Id = draft.Id, Version = version, AccountId = account.Id });
    }

    [Fact]
    public async Task A_dropped_draft_is_gone_and_a_file_that_is_no_report_is_refused()
    {
        var draft = await StartAsync();
        await home.PostAsync<DiscardShareReportResponse>($"{Root}/{draft.Id}:discard", new DiscardShareReportRequest());
        await home.Client.CallRawAsync(HttpMethod.Get, $"{Root}/{draft.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
        Assert.Empty((await home.GetAsync<ListShareReportsResponse>(Root)).Reports);
        await home.PostRawAsync(Root, new StartShareReportRequest { FileName = "x.xls", Content = ByteString.CopyFromUtf8("not a report") }).AssertRefusedAsync(StatusCode.InvalidArgument);
    }

    [Fact]
    public async Task Another_adult_sees_the_same_and_a_child_or_a_stranger_nothing()
    {
        await AddAccountAsync();
        var draft = await StartAsync();
        using var sam = await fixture.ApiClientAsync(host, Prospera.Server.Auth.ProsperaRoles.Member, ProsperaFixture.NewSubject("sam"));
        // Not linked to a person yet: looking is free, a change isn't.
        Assert.Equal(draft.Id, (await sam.CallAsync<GetShareReportResponse>(HttpMethod.Get, $"{Root}/{draft.Id}")).Report.Id);
        using (var refused = await sam.CallRawAsync(HttpMethod.Post, $"{Root}/{draft.Id}:discard", new DiscardShareReportRequest())) Assert.False(refused.IsSuccessStatusCode);
        await sam.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { PersonId = home.Sam.Id });

        foreach (var role in (string?[])[ProsperaFixture.Child, ProsperaFixture.NoRole, null])
        {
            using var other = await fixture.ApiClientAsync(host, role, ProsperaFixture.NewSubject("robin"));
            foreach (var (method, address, body) in new (HttpMethod, string, IMessage?)[]
            {
                (HttpMethod.Get, Root, null), (HttpMethod.Get, $"{Root}/{draft.Id}", null), (HttpMethod.Post, $"{Root}/{draft.Id}:discard", new DiscardShareReportRequest()),
                (HttpMethod.Post, $"{Root}/{draft.Id}:undo", new UndoShareReportRequest()),
            })
            {
                using var response = await other.CallRawAsync(method, address, body);
                // Foyer says to some that there is no such part.
                Assert.True(role is null ? response.StatusCode == HttpStatusCode.Unauthorized : response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"{role}: {(int)response.StatusCode}");
            }
        }

        await sam.CallAsync<DiscardShareReportResponse>(HttpMethod.Post, $"{Root}/{draft.Id}:discard", new DiscardShareReportRequest());
    }

    [Fact]
    public async Task On_the_pages_it_goes_from_the_import_page_to_the_shares_and_out_again()
    {
        await AddAccountAsync();
        using var sent = await DropAsync(("nabtrade.xls", Sample));
        var page = sent.Headers.Location!.OriginalString;
        Assert.StartsWith("/prospera/import/shares/", page, StringComparison.Ordinal);
        var html = await browser.ReadPageAsync(page);
        Assert.Contains("Into Index funds.", html, StringComparison.Ordinal);
        Assert.Contains("Ends at 150 units, as the report has.", html, StringComparison.Ordinal);
        Assert.DoesNotContain("NT0000001", html, StringComparison.Ordinal);

        // Nothing ticked is refused beside the plan.
        using var none = await browser.SendFormAsync(page, page + "/confirm");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, none.StatusCode);
        using var confirmed = await browser.SendFormAsync(page, page + "/confirm", ("codes", "KSM"), ("codes", "OGB"));
        Assert.Equal(page, confirmed.Headers.Location?.OriginalString);
        Assert.Contains("Report brought in", await browser.ReadPageAsync(page), StringComparison.Ordinal);
        Assert.Equal(["KSM", "OGB"], (await SecuritiesAsync()).Keys.Order());
        Assert.Contains("imported nabtrade.xls into Index funds", Pages.Words(await browser.ReadPageAsync("/prospera/changes?what=shares")), StringComparison.Ordinal);

        using var undone = await browser.SendFormAsync(page + "/undo", page + "/undo");
        Assert.Contains("Report taken out", await browser.ReadPageAsync(page), StringComparison.Ordinal);
        Assert.Empty(await SecuritiesAsync());
    }

    [Fact]
    public async Task Among_bank_files_a_report_waits_by_itself_and_they_go_on_as_ever()
    {
        await AddAccountAsync();
        var bank = Encoding.UTF8.GetBytes("Date,Description,Amount\n03/12/2026,Invented Grocer,-20.00\n");
        using var sent = await DropAsync(("bank.csv", bank), ("nabtrade.xls", Sample));
        var next = sent.Headers.Location!.OriginalString;
        Assert.DoesNotContain("/shares/", next, StringComparison.Ordinal);
        Assert.Contains("A shares report waits separately.", await browser.ReadPageAsync(next), StringComparison.Ordinal);
        Assert.Single((await home.GetAsync<ListImportsResponse>("/prospera/v1/imports")).Imports);
        Assert.Single((await home.GetAsync<ListShareReportsResponse>(Root)).Reports);
    }

    [Fact]
    public async Task A_new_shares_account_can_be_made_for_it()
    {
        using var sent = await DropAsync(("nabtrade.xls", Sample));
        var page = sent.Headers.Location!.OriginalString;
        Assert.Contains("Which account is this report for?", await browser.ReadPageAsync(page), StringComparison.Ordinal);
        using var added = await browser.SendFormAsync(page, page + "/new-account", ("name", "Long shelf"), ("institution", "nabtrade"), ("owners", home.Alex.Id));
        Assert.Contains("Into Long shelf.", await browser.ReadPageAsync(page), StringComparison.Ordinal);
    }

    private async Task<HttpResponseMessage> DropAsync(params (string Name, byte[] Content)[] files)
    {
        using var token = Pages.FormRequest(await browser.ReadPageAsync("/prospera/import"), "/prospera/import/upload");
        using var form = new MultipartFormDataContent { { new StringContent(Uri.UnescapeDataString((await token.Content!.ReadAsStringAsync(Ct)).Split('=', 2)[1])), "__RequestVerificationToken" } };
        foreach (var (name, content) in files) form.Add(new ByteArrayContent(content), "content", name);
        var response = await browser.PostAsync("/prospera/import/upload", form, Ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response;
    }
}
