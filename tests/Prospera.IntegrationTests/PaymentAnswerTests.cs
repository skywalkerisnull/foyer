using System.Net;
using System.Net.Http.Json;
using Foyer.Tests;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>What a person says of whether a payment will happen again: what is kept, for which rows, and that the forecast goes by it.</summary>
public class PaymentAnswerTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    /// <summary>A Monday, so the weeks end the day before.</summary>
    private static readonly DateOnly Today = new(2026, 12, 28);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Address(string id) => $"/prospera/v1/transactions/{id}/answer";

    private static Task<PaymentAnswer> ReadAsync(Household home, Transaction row) => home.GetAsync<PaymentAnswer>(Address(row.Id));

    private static SetPaymentAnswerRequest Saying(Transaction row, PaymentAnswerKind kind, uint version = 0) => new() { TransactionId = row.Id, Kind = kind, Version = version };

    private static Task<PaymentAnswer> SayAsync(Household home, Transaction row, PaymentAnswerKind kind, uint version = 0) => home.PutAsync<PaymentAnswer>(Address(row.Id), Saying(row, kind, version));

    private static Task<HttpResponseMessage> SayRawAsync(Household home, Transaction row, PaymentAnswerKind kind, uint version = 0) => home.PutRawAsync(Address(row.Id), Saying(row, kind, version));

    private static Task<RunForecastResponse> RunAsync(Household home) => home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });

    private static long Weekly(RunForecastResponse run, ForecastGapKind kind) => run.Gaps.Where(g => g.Kind == kind).Sum(g => g.WeeklyCents);

    private static Google.Type.Date Ago(int days) => Today.AddDays(-days) is var on ? Day(on.Year, on.Month, on.Day) : null!;

    private static async Task<Account> OpenAsync(Household home, AccountKind kind = AccountKind.Transaction)
    {
        var request = home.NewAccount(kind, 200_000_00);
        request.OpeningDate = Day(2025, 12, 1);
        return await home.AddAsync(request);
    }

    private static async Task<(Transaction Out, Transaction In)> MoveAsync(Household home, Account from, Account to, Google.Type.Date day, long cents)
    {
        var (left, arrived) = (await home.SpendAsync(from, day, -cents, "Moved"), await home.SpendAsync(to, day, cents, "Moved"));
        // Prospera may have linked them by itself.
        if ((await home.ReadAsync(left)).TransferTransactionId.Length == 0) await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = left.Id, InId = arrived.Id });
        return (left, arrived);
    }

    /// <summary>$100 a week 52 times, the first 360 days ago, where the records begin, and a car of $24,000 three weeks ago.</summary>
    private static async Task<Transaction> CarAsync(Household home, Account from)
    {
        for (var week = 51; week >= 0; week--) await home.SpendAsync(from, Ago((7 * week) + 3), -100_00, "Any Market");
        await home.SpendAsync(from, Ago(1), 1);
        return await home.SpendAsync(from, Ago(20), -24_000_00, "Any Dealer");
    }

    [Fact]
    public async Task An_answer_is_kept_changed_and_taken_back()
    {
        using var home = await CreateAsync(fixture);
        var row = await home.SpendAsync(await home.AddAsync(), Day(2026, 2, 3), -900_00);
        Assert.Equal((row.Id, PaymentAnswerKind.None, 0u), await ReadAsync(home, row) is var none ? (none.TransactionId, none.Kind, none.Version) : default);

        var said = await SayAsync(home, row, PaymentAnswerKind.OneOff);
        Assert.Equal((PaymentAnswerKind.OneOff, true), (said.Kind, said.Version > 0));
        Assert.Equal(said, await ReadAsync(home, row));
        var other = await SayAsync(home, row, PaymentAnswerKind.Again, said.Version);
        var back = await SayAsync(home, row, PaymentAnswerKind.None, other.Version);

        Assert.Equal((PaymentAnswerKind.None, 0u), (back.Kind, back.Version));
        // Who and what, as of any other change, and nothing of the payment.
        var changes = (await home.ChangesAsync(row.Id)).Where(c => c.Action == "answered").ToList();
        Assert.Equal([("", "one-off"), ("one-off", "will happen again"), ("will happen again", "")], changes.OrderBy(c => c.At).Select(c => (c.Fields.Single().OldValue, c.Fields.Single().NewValue)));
        Assert.All(changes, c => Assert.Equal(home.Alex.Id, c.PersonId));
    }

    [Fact]
    public async Task What_is_no_answer_is_refused_beside_its_field()
    {
        using var home = await CreateAsync(fixture);
        var row = await home.SpendAsync(await home.AddAsync(), Day(2026, 2, 3), -900_00);

        var refused = await SayRawAsync(home, row, PaymentAnswerKind.Unspecified).AssertRefusedAsync(StatusCode.InvalidArgument);
        Assert.Contains("\"kind\"", refused.ToString());
        refused = await home.PutRawAsync(Address("nothing"), new SetPaymentAnswerRequest { TransactionId = "nothing", Kind = PaymentAnswerKind.OneOff }).AssertRefusedAsync(StatusCode.InvalidArgument);
        Assert.Contains("transaction_id", refused.ToString());
        await SayRawAsync(home, new() { Id = Guid.NewGuid().ToString() }, PaymentAnswerKind.OneOff).AssertRefusedAsync(StatusCode.NotFound);
    }

    /// <summary>The second of two people is told that it changed, unless both said the same.</summary>
    [Fact]
    public async Task Two_at_once_do_not_overwrite_each_other()
    {
        using var home = await CreateAsync(fixture);
        var row = await home.SpendAsync(await home.AddAsync(), Day(2026, 2, 3), -900_00);

        var first = await SayAsync(home, row, PaymentAnswerKind.OneOff);
        await SayRawAsync(home, row, PaymentAnswerKind.Again).AssertRefusedAsync(StatusCode.Aborted);
        await SayRawAsync(home, row, PaymentAnswerKind.None).AssertRefusedAsync(StatusCode.Aborted);
        Assert.Equal(first, await SayAsync(home, row, PaymentAnswerKind.OneOff));

        var answers = await Task.WhenAll(SayRawAsync(home, row, PaymentAnswerKind.Again, first.Version), SayRawAsync(home, row, PaymentAnswerKind.None, first.Version));
        Assert.Single(answers, a => a.IsSuccessStatusCode);
        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.Conflict);
    }

    /// <summary>Whichever side it is said from, it is on both, and the version is that of the side the money left.</summary>
    [Fact]
    public async Task A_transfer_has_one_answer_from_either_side()
    {
        using var home = await CreateAsync(fixture);
        var (left, arrived) = await MoveAsync(home, await home.AddAsync(), await home.AddAsync(AccountKind.Savings), Day(2026, 2, 3), 8_123_45);

        var said = await SayAsync(home, arrived, PaymentAnswerKind.OneOff);
        var read = await ReadAsync(home, left);
        Assert.Equal((left.Id, PaymentAnswerKind.OneOff, said.Version), (read.TransactionId, read.Kind, read.Version));
        // Read from one side, and changed from the other.
        var other = await SayAsync(home, arrived, PaymentAnswerKind.Again, read.Version);
        Assert.Equal((PaymentAnswerKind.Again, other.Version), await ReadAsync(home, left) is var now ? (now.Kind, now.Version) : default);

        // Unlinked, each keeps it. Then they are two payments.
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{left.Id}:unlinkTransfer", new UnlinkTransferRequest());
        await SayAsync(home, left, PaymentAnswerKind.None, (await ReadAsync(home, left)).Version);
        Assert.Equal((PaymentAnswerKind.None, PaymentAnswerKind.Again), ((await ReadAsync(home, left)).Kind, (await ReadAsync(home, arrived)).Kind));
    }

    [Fact]
    public async Task Of_two_answered_before_they_were_linked_the_side_that_the_money_left_decides()
    {
        using var home = await CreateAsync(fixture);
        var (one, two) = (await home.AddAsync(), await home.AddAsync(AccountKind.Savings));
        // Days apart, so that nothing links them by itself.
        var (left, arrived) = (await home.SpendAsync(one, Day(2026, 2, 1), -7_123_45, "Out"), await home.SpendAsync(two, Day(2026, 2, 4), 7_123_45, "In"));
        if ((await home.ReadAsync(left)).TransferTransactionId.Length > 0) await home.PostAsync<Transaction>($"/prospera/v1/transactions/{left.Id}:unlinkTransfer", new UnlinkTransferRequest());
        var only = await SayAsync(home, arrived, PaymentAnswerKind.Again);

        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = left.Id, InId = arrived.Id });
        var read = await ReadAsync(home, left);
        Assert.Equal((PaymentAnswerKind.Again, only.Version), (read.Kind, read.Version));

        // Set from the side that had none, with the other's version: both have it.
        await SayAsync(home, left, PaymentAnswerKind.OneOff, read.Version);
        Assert.Equal(PaymentAnswerKind.OneOff, (await ReadAsync(home, arrived)).Kind);

        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{left.Id}:unlinkTransfer", new UnlinkTransferRequest());
        await SayAsync(home, arrived, PaymentAnswerKind.Again, (await ReadAsync(home, arrived)).Version);
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = left.Id, InId = arrived.Id });
        Assert.Equal((PaymentAnswerKind.OneOff, PaymentAnswerKind.OneOff), ((await ReadAsync(home, left)).Kind, (await ReadAsync(home, arrived)).Kind));
    }

    [Fact]
    public async Task Only_when_every_account_it_is_on_is_closed_is_it_refused()
    {
        using var home = await CreateAsync(fixture);
        var (everyday, savings) = (await home.AddAsync(), await home.AddAsync(AccountKind.Savings));
        var (left, arrived) = await MoveAsync(home, everyday, savings, Day(2026, 2, 3), 9_123_45);
        await home.SpendAsync(savings, Day(2026, 2, 4), -9_123_45, "Out again");
        await home.CloseAsync(await home.AccountAsync(savings.Id));

        await SayAsync(home, arrived, PaymentAnswerKind.OneOff);
        Assert.Equal(PaymentAnswerKind.OneOff, (await ReadAsync(home, left)).Kind);

        await home.SpendAsync(everyday, Day(2026, 2, 4), 9_123_45, "In again");
        await home.CloseAsync(await home.AccountAsync(everyday.Id));
        await SayRawAsync(home, left, PaymentAnswerKind.None, (await ReadAsync(home, left)).Version).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Deleting_a_transaction_or_removing_its_import_takes_its_answer()
    {
        using var home = await CreateAsync(fixture);
        var (everyday, savings) = (await home.AddAsync(), await home.AddAsync(AccountKind.Savings));
        var typed = await home.SpendAsync(everyday, Day(2026, 2, 1), -50_00);
        await SayAsync(home, typed, PaymentAnswerKind.OneOff);
        Assert.True((await home.DeleteRawAsync($"/prospera/v1/transactions/{typed.Id}")).IsSuccessStatusCode);

        var draft = await home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest
        {
            AccountId = everyday.Id, FileName = "any.csv", Content = ByteString.CopyFromUtf8("Date,Amount,Description\n03/02/2026,-6123.45,To savings\n04/02/2026,-5.00,Invented Coffee\n"),
        });
        var import = await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
        var left = (await home.TransactionsAsync(everyday)).Single(t => t.AmountCents == -6_123_45);
        var arrived = await home.SpendAsync(savings, Day(2026, 2, 3), 6_123_45);
        if ((await home.ReadAsync(left)).TransferTransactionId.Length == 0) await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = left.Id, InId = arrived.Id });
        await SayAsync(home, left, PaymentAnswerKind.OneOff);

        Assert.Equal(1, (await home.GetAsync<GetImportResponse>($"/prospera/v1/imports/{import.Id}")).Keeping.Answered);
        await home.RemoveImportAsync(import);

        // The other side is a payment of another file, and keeps its own.
        Assert.Equal(PaymentAnswerKind.OneOff, (await ReadAsync(home, arrived)).Kind);
        var gone = new[] { Guid.Parse(typed.Id), Guid.Parse(left.Id) };
        Assert.Equal(0, await fixture.WithDatabaseAsync(db => db.PaymentAnswers.CountAsync(a => gone.Contains(a.TransactionId), Ct)));
    }

    /// <summary>
    /// Nothing like the car came in the 360 days there are records of, so it came once in those: $24,000 for 91 days of 360 is $6,066.67, and $466.67 for each of the 13 weeks. The same with everything unusual counted: the rule for the very largest is there too.
    /// </summary>
    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    [Setting("prospera.leave_out_unusual")]
    public async Task The_forecast_goes_by_what_was_said(string leavesOut)
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var car = await CarAsync(home, await OpenAsync(home));
        (await home.Client.PutAsJsonAsync("/v1/settings/prospera.leave_out_unusual", new { value = leavesOut }, Ct)).EnsureSuccessStatusCode();
        var before = await RunAsync(home);
        Assert.Equal((car.Id, 100_00L), (Assert.Single(Assert.Single(before.Gaps, g => g.Kind == ForecastGapKind.OneOffSpendingLeftOut).OneOffs).TransactionId, Weekly(before, ForecastGapKind.SpendingFromHistory)));
        Assert.Empty(before.Answered);

        var said = await SayAsync(home, car, PaymentAnswerKind.Again);

        var after = await RunAsync(home);
        Assert.Equal(100_00 + 466_67, Weekly(after, ForecastGapKind.SpendingFromHistory));
        Assert.DoesNotContain(after.Gaps, g => g.Kind == ForecastGapKind.OneOffSpendingLeftOut);
        var one = Assert.Single(after.Answered);
        Assert.Equal((car.Id, 24_000_00L, PaymentAnswerKind.Again, said.Version, false), (one.TransactionId, one.Cents, one.Kind, one.Version, one.MoneyIn));
        Assert.Equal(466_67, one.WeeklyCents);

        // Taken back, all is as it was, to the cent.
        await SayAsync(home, car, PaymentAnswerKind.None, said.Version);
        Assert.Equal(before, await RunAsync(home));
    }

    [Fact]
    public async Task A_transfer_goes_by_what_was_said_from_either_side()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (everyday, savings) = (await OpenAsync(home), await OpenAsync(home, AccountKind.Savings));
        for (var week = 51; week >= 0; week--) await MoveAsync(home, everyday, savings, Ago((7 * week) + 3), 100_00);
        var (_, arrived) = await MoveAsync(home, everyday, savings, Ago(24), 13_000_00);
        await home.SpendAsync(everyday, Ago(1), -1);
        Assert.Equal(100_00, Weekly(await RunAsync(home), ForecastGapKind.TransfersFromHistory));

        await SayAsync(home, arrived, PaymentAnswerKind.Again);

        var run = await RunAsync(home);
        // Once in the 360 days there are records of: $13,000 for 91 days of 360 is $3,286.11, and $252.78 for each of the 13 weeks.
        Assert.Equal(100_00 + 252_78, Weekly(run, ForecastGapKind.TransfersFromHistory));
        Assert.Equal((everyday.Id, savings.Id, 13_000_00L), Assert.Single(run.Answered) is var one ? (one.FromAccountId, one.ToAccountId, one.Cents) : default);
    }

    /// <summary>Two sides that are marked and not linked, as $10 was kept on the way. What is told is the one that was answered, so taking that back takes it back.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_was_said_of_a_side_that_is_only_marked_can_be_taken_back(bool ofArrived)
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (everyday, savings) = (await OpenAsync(home), await OpenAsync(home, AccountKind.Savings));
        var left = await MarkedAsync(home, await home.SpendAsync(everyday, Ago(24), -13_000_00, "Sent"), savings);
        var arrived = await MarkedAsync(home, await home.SpendAsync(savings, Ago(24), 12_990_00, "Got"), everyday);
        Assert.Equal(("", ""), (left.TransferTransactionId, arrived.TransferTransactionId));
        await home.SpendAsync(everyday, Ago(1), -1);
        var answered = ofArrived ? arrived : left;
        await SayAsync(home, answered, PaymentAnswerKind.OneOff);

        var one = Assert.Single((await RunAsync(home)).Answered);
        Assert.Equal((answered.Id, PaymentAnswerKind.OneOff), (one.TransactionId, one.Kind));
        await home.PutAsync<PaymentAnswer>(Address(one.TransactionId), new SetPaymentAnswerRequest { TransactionId = one.TransactionId, Kind = PaymentAnswerKind.None, Version = one.Version });

        Assert.Empty((await RunAsync(home)).Answered);
        Assert.Equal(PaymentAnswerKind.None, (await ReadAsync(home, answered)).Kind);
    }

    /// <summary>Each side was answered by itself. The one that the money left holds, and once that is taken back the other does.</summary>
    [Fact]
    public async Task Of_two_answers_the_forecast_says_that_the_other_will_hold()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (everyday, savings) = (await OpenAsync(home), await OpenAsync(home, AccountKind.Savings));
        var left = await MarkedAsync(home, await home.SpendAsync(everyday, Ago(24), -13_000_00, "Sent"), savings);
        var arrived = await MarkedAsync(home, await home.SpendAsync(savings, Ago(24), 12_990_00, "Got"), everyday);
        await home.SpendAsync(everyday, Ago(1), -1);
        await SayAsync(home, left, PaymentAnswerKind.OneOff);
        await SayAsync(home, arrived, PaymentAnswerKind.Again);

        var first = Assert.Single((await RunAsync(home)).Answered);
        Assert.Equal((left.Id, PaymentAnswerKind.OneOff, true), (first.TransactionId, first.Kind, first.OtherAnswered));
        await SayAsync(home, left, PaymentAnswerKind.None, first.Version);

        var then = Assert.Single((await RunAsync(home)).Answered);
        Assert.Equal((arrived.Id, PaymentAnswerKind.Again, false), (then.TransactionId, then.Kind, then.OtherAnswered));
    }

    /// <summary>One transfer to a budget with two accounts, a part to each: the forecast has it once, also where the past days that are stood on had it.</summary>
    [Theory]
    [InlineData(120)]
    [InlineData(20)]
    public async Task A_transfer_that_reached_two_accounts_of_a_budget_stops_no_forecast(int daysAgo)
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var request = home.NewJointAccount(AccountKind.Transaction, 200_000_00);
        request.OpeningDate = Day(2025, 12, 1);
        var (joint, main, second) = (await home.AddAsync(request), await OpenAsync(home), await OpenAsync(home));
        for (var week = 51; week >= 0; week--)
        {
            await home.SpendAsync(joint, Ago((7 * week) + 3), -100_00, "Any Market");
            await home.SpendAsync(main, Ago((7 * week) + 3), -100_00, "Any Market");
        }

        await MarkedAsync(home, await home.SpendAsync(joint, Ago(daysAgo), -3_000_00, "Sent"), main);
        await MarkedAsync(home, await home.SpendAsync(main, Ago(daysAgo), 2_000_00, "Got"), joint);
        await MarkedAsync(home, await home.SpendAsync(second, Ago(daysAgo), 1_000_00, "Got"), joint);

        var once = (await RunAsync(home)).Gaps.Where(g => g.Kind == ForecastGapKind.OneOffTransferLeftOut).SelectMany(g => g.OneOffs).ToList();

        Assert.Equal(daysAgo < 91 ? [3_000_00L] : [], once.Select(o => o.Cents));
    }

    private static Task<Transaction> MarkedAsync(Household home, Transaction row, Account other) =>
        home.PostAsync<Transaction>($"/prospera/v1/transactions/{row.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = other.Id });

    /// <summary>
    /// Twenty weeks of records, $100 in each, and a car three weeks ago. They begin less than 13 weeks before the 13 that count, too late to tell, so it is in: $1,300 and $24,000 are $25,300, and a thirteenth
    /// is $1,946.16, rounded up. Once it was a one-off, $100. Taken to go on it is as it was, and isn't asked about again.
    /// </summary>
    [Fact]
    public async Task With_short_records_a_person_says_what_nobody_can_tell()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await OpenAsync(home);
        for (var week = 19; week >= 0; week--) await home.SpendAsync(everyday, Ago((7 * week) + 1), -100_00, "Any Market");
        var car = await home.SpendAsync(everyday, Ago(20), -24_000_00, "Any Dealer");

        var run = await RunAsync(home);
        var said = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.SpendingFromHistory);
        Assert.Equal(1_946_16, said.WeeklyCents);
        Assert.Contains("One payment of $24,000.00 in it is far bigger than the rest and taken to go on, as the records are too short to tell. Say whether it was a one-off, or import older files.", said.Message);
        Assert.Equal((car.Id, 24_000_00L, Ago(20)), Assert.Single(said.Unsure) is var one ? (one.TransactionId, one.Cents, one.Date) : default);

        var answer = await SayAsync(home, car, PaymentAnswerKind.OneOff);
        run = await RunAsync(home);
        said = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.SpendingFromHistory);
        Assert.Equal((100_00, 0), (said.WeeklyCents, said.Unsure.Count));
        Assert.DoesNotContain("far bigger", said.Message);
        Assert.Equal((car.Id, PaymentAnswerKind.OneOff), Assert.Single(run.Answered) is var told ? (told.TransactionId, told.Kind) : default);

        await SayAsync(home, car, PaymentAnswerKind.Again, answer.Version);
        said = Assert.Single((await RunAsync(home)).Gaps, g => g.Kind == ForecastGapKind.SpendingFromHistory);
        Assert.Equal((1_946_16, 0), (said.WeeklyCents, said.Unsure.Count));
    }

    /// <summary>
    /// The same for a transfer in the first two months of both accounts. The accounts were opened a year ago, so the average is of all 13 weeks: seven of $100 and $13,000 are $13,700,
    /// and a thirteenth is $1,053.85, rounded up. Without the large one, $53.85.
    /// </summary>
    [Fact]
    public async Task A_transfer_in_the_first_two_months_is_settled_by_a_person_too()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var (everyday, savings) = (await OpenAsync(home), await OpenAsync(home, AccountKind.Savings));
        for (var week = 6; week >= 0; week--) await MoveAsync(home, everyday, savings, Ago((7 * week) + 1), 100_00);
        var (left, _) = await MoveAsync(home, everyday, savings, Ago(24), 13_000_00);

        var said = Assert.Single((await RunAsync(home)).Gaps, g => g.Kind == ForecastGapKind.TransfersFromHistory);
        Assert.Equal(1_053_85, said.WeeklyCents);
        Assert.Contains("It is taken to go on: say whether it was a one-off.", said.Message);
        Assert.Equal((left.Id, 13_000_00L), Assert.Single(said.Unsure) is var one ? (one.TransactionId, one.Cents) : default);

        await SayAsync(home, left, PaymentAnswerKind.OneOff);

        said = Assert.Single((await RunAsync(home)).Gaps, g => g.Kind == ForecastGapKind.TransfersFromHistory);
        Assert.Equal((53_85, 0), (said.WeeklyCents, said.Unsure.Count));
    }

    /// <summary>What counts already, week by week, doesn't once it was a one-off.</summary>
    [Fact]
    public async Task What_counted_does_not_once_it_was_a_one_off()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await OpenAsync(home);
        for (var week = 51; week >= 0; week--) await home.SpendAsync(everyday, Ago((7 * week) + 3), -100_00, "Any Market");
        await home.SpendAsync(everyday, Ago(1), 1);
        var row = (await home.TransactionsAsync(everyday)).First(t => t.AmountCents == -100_00);

        await SayAsync(home, row, PaymentAnswerKind.OneOff);

        Assert.InRange(Weekly(await RunAsync(home), ForecastGapKind.SpendingFromHistory), 92_00, 93_00);
    }

    /// <summary>Neither call is open to an assistant. Its forecast has the better figure, and nothing of which payment, what was said or that anything was (ADR-0004).</summary>
    [Fact]
    public async Task An_assistant_gets_no_answer_and_cannot_give_one()
    {
        await using var scene = await AssistantScene.EmptyAsync(fixture);
        var everyday = await OpenAsync(scene.Home);
        for (var week = 51; week >= 0; week--) await scene.Home.SpendAsync(everyday, Ago((7 * week) + 10), -100_00, "Any Market");
        var (car, boat) = (await scene.Home.SpendAsync(everyday, Ago(30), -24_000_00, "Any Dealer"), await scene.Home.SpendAsync(everyday, Ago(40), -60_000_00, "Any Yard"));
        await SayAsync(scene.Home, car, PaymentAnswerKind.Again);
        await scene.BothAllowAsync();
        using var assistant = await scene.AssistantAsync(fixture);

        Assert.Equal(HttpStatusCode.Forbidden, (await assistant.CallRawAsync(HttpMethod.Get, Address(car.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await assistant.CallRawAsync(HttpMethod.Put, Address(car.Id), Saying(car, PaymentAnswerKind.OneOff))).StatusCode);

        var own = await RunAsync(scene.Home);
        var told = (await assistant.CallAsync<CompareScenariosResponse>(HttpMethod.Post, "/prospera/v1/scenarios:compare", new CompareScenariosRequest { Years = 1 })).Baseline.Forecast;
        Assert.Equal((car.Id, boat.Id), (Assert.Single(own.Answered).TransactionId, Assert.Single(own.Gaps.SelectMany(g => g.OneOffs)).TransactionId));
        Assert.Equal(own.Points[^1].NetWorthCents, told.Points[^1].NetWorthCents);
        Assert.Empty(told.Answered);
        Assert.Empty(told.Gaps.SelectMany(g => g.OneOffs));
        Assert.All(new[] { car.Id, boat.Id }, id => Assert.DoesNotContain(id, told.ToString()));
    }

    /// <summary>Plain posts, as a browser without scripts sends them: from the forecast's details, then from the transaction's own page.</summary>
    [Fact]
    public async Task The_buttons_work_as_plain_forms_and_the_answer_stays_with_a_way_back()
    {
        await using var host = fixture.OnNewDatabase(Today);
        var subject = ProsperaFixture.NewSubject();
        using var home = await CreateAsync(fixture, host, subject);
        var car = await CarAsync(home, await OpenAsync(home));
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        const string Details = "/prospera/forecast/details";
        var (there, own) = ($"{Details}/{car.Id}", $"/prospera/transactions/{car.Id}");

        using var again = await browser.SendFormAsync(Details, there + "/again");
        Assert.Equal((HttpStatusCode.Redirect, Details), (again.StatusCode, again.Headers.Location?.ToString()));
        var html = await browser.ReadPageAsync(Details);
        Assert.Matches("(?s)What was said.*?\\$24,000\\.00 on 8 December 2026.*?Will happen again: \\$467 a week.*?Undo", html);

        using var undone = await browser.SendFormAsync(Details, there + "/undo");
        Assert.DoesNotContain("What was said", await browser.ReadPageAsync(Details));
        Assert.Equal(PaymentAnswerKind.None, (await ReadAsync(home, car)).Kind);

        // What was on the page before someone else answered is refused, and shows their answer.
        var before = await browser.ReadPageAsync(own);
        using var oneOff = await browser.SendFormAsync(own, own + "/answer/one-off");
        Assert.Equal(own, oneOff.Headers.Location?.ToString());
        Assert.Equal(PaymentAnswerKind.OneOff, (await ReadAsync(home, car)).Kind);
        using var late = await browser.SendAsync(Pages.FormRequest(before, own + "/answer/again"), Ct);
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Matches("(?s)In the forecast.*?<span>One-off</span>.*?Undo", await late.ReadHtmlAsync());
    }
}
