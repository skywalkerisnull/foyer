using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Imports;
using Prospera.Server.Transactions;
using Prospera.Server.Web;

namespace Prospera.UnitTests.Imports;

/// <summary>What the page for several files asks, sends and refuses.</summary>
public class ImportsTogetherTests
{
    private static readonly string Alex = Guid.NewGuid().ToString();

    private static ImportPlanAccount Account(bool hasNumber, int count = 1, string lastFour = "2223", int[]? mayBe = null) => new()
    {
        HasNumber = hasNumber, TransactionCount = count, OpeningKnown = true, FileAccount = new() { LastFour = hasNumber ? lastFour : "" }, MayBe = { mayBe ?? [] }, Files = { new ImportPlanFile { Import = new() { Id = Guid.NewGuid().ToString() } } },
    };

    private static GetImportPlanResponse Plan(params ImportPlanAccount[] accounts) => new() { Accounts = { accounts } };

    private static Account Open(string lastFour) => new() { Id = Guid.NewGuid().ToString(), LastFour = lastFour };

    [Fact]
    public void Files_without_a_full_number_can_be_said_to_be_the_same_account()
    {
        var plan = Plan(Account(false), Account(false), Account(true), Account(true), Account(false, count: 0));

        Assert.Equal([1, 2, 3], ImportsTogether.OthersThan(plan, 0));
        Assert.Equal([0, 1], ImportsTogether.OthersThan(plan, 2)); // two different full numbers are two accounts
        Assert.Equal([1], ImportsTogether.OthersThan(Plan(Account(true, mayBe: [1]), Account(true, mayBe: [0])), 0));
    }

    [Fact]
    public void A_new_account_is_only_taken_for_granted_when_nothing_could_be_the_same()
    {
        var known = Account(true);
        Assert.True(ImportsTogether.IsSurelyNew(Plan(known, Account(true)), 0, [Open("9999")]));

        Assert.False(ImportsTogether.IsSurelyNew(Plan(Account(false)), 0, []));
        Assert.False(ImportsTogether.IsSurelyNew(Plan(known, Account(false)), 0, []));
        Assert.False(ImportsTogether.IsSurelyNew(Plan(known), 0, [Open("")]));
        Assert.False(ImportsTogether.IsSurelyNew(Plan(known), 0, [Open("2223")]));
        Assert.False(ImportsTogether.IsSurelyNew(Plan(Account(true, mayBe: [1]), Account(true, mayBe: [0])), 0, []));
        var there = Account(true);
        there.MostlyInAccountId = Guid.NewGuid().ToString();
        Assert.False(ImportsTogether.IsSurelyNew(Plan(there), 0, [Open("9999")]));
    }

    private static (ImportPlanFile File, ImportPreview Preview) Agreed() => (new() { NewRows = 2, MoneyInCents = 5_00, MoneyOutCents = 3_00 }, new()
    {
        Counts = new() { NewRows = 2 },
        Rows = { new ImportRow { State = ImportRowState.New, AmountCents = 5_00 }, new ImportRow { State = ImportRowState.New, AmountCents = -3_00 }, new ImportRow { State = ImportRowState.AlreadyImported, AmountCents = 9 } },
    });

    [Fact]
    public void Only_what_the_page_showed_is_confirmed()
    {
        var (file, preview) = Agreed();
        Assert.True(ImportsTogether.Agrees(file, preview));

        // As many rows, with their signs the other way round.
        (file, preview) = Agreed();
        foreach (var row in preview.Rows) row.AmountCents = -row.AmountCents;
        Assert.False(ImportsTogether.Agrees(file, preview));

        // A row before the opening, which the page didn't say would move.
        (file, preview) = Agreed();
        preview.RowsBeforeOpening = 1;
        Assert.False(ImportsTogether.Agrees(file, preview));

        (file, preview) = Agreed();
        (file.NewOpening, preview.SuggestedOpening, preview.SuggestedOpeningShiftCents) = (new() { BalanceCents = 1 }, new() { BalanceCents = 1 }, -250_00);
        Assert.False(ImportsTogether.Agrees(file, preview));

        // One that the file itself doesn't suggest, unless it leads exactly to the opening there is: 5.00 in and 3.00 out.
        (file, preview) = Agreed();
        file.NewOpening = new() { BalanceCents = 120_00 };
        Assert.False(ImportsTogether.Agrees(file, preview));
        Assert.False(ImportsTogether.Agrees(file, preview, 0));
        Assert.True(ImportsTogether.Agrees(file, preview, 122_00));
        preview.SuggestedOpening = new() { BalanceCents = 120_00 };
        Assert.True(ImportsTogether.Agrees(file, preview));

        (file, preview) = Agreed();
        preview.Mismatch = "Another number.";
        Assert.False(ImportsTogether.Agrees(file, preview));
    }

    [Fact]
    public void Repeats_the_balance_counts_are_part_of_what_is_confirmed()
    {
        var (file, preview) = Agreed();
        preview.Rows.Add(new ImportRow { State = ImportRowState.PossibleDuplicate, AmountCents = 1_00 });
        preview.Counts.PossibleDuplicates = 1;
        (file.PossibleDuplicates, file.Repeats, file.NewRows, file.MoneyInCents) = (1, ImportRepeats.Separate, 3, 6_00);
        Assert.True(ImportsTogether.Agrees(file, preview));
    }

    [Fact]
    public void Every_answer_is_checked_before_anything_is_added()
    {
        var (card, everyday) = (Guid.NewGuid(), Guid.NewGuid());
        MatchAccount[] accounts = [new(card, "Card", "1111", AccountKind.CreditCard, true), new(everyday, "Closed", null, AccountKind.Transaction, false)];
        ImportPlanAccount[] asked = [Account(true), Account(false), Account(false)];
        var keys = asked.Select(ImportAnswers.Key).ToArray();
        var fine = new ImportAccountAnswer { ImportId = keys[0], NewAccount = new() { Name = "New", Owners = { new AccountOwner { PersonId = Alex } } } };
        IReadOnlyDictionary<string, string> Check(Func<Guid, MatchAccount, string> mismatch, params ImportAccountAnswer[] answers) => ImportAnswers.Check(asked, answers, accounts, mismatch, (_, _) => false);
        static string None(Guid draft, MatchAccount account) => "";

        Assert.Empty(Check(None, fine, new() { ImportId = keys[1], SameAs = keys[0] }, new() { ImportId = keys[2], AccountId = card.ToString() }));
        Assert.Equal(["answers"], Check(None, fine).Keys);
        // The last disagrees only through the one that is the same as it.
        Assert.Equal(["answers[2].account_id"], Check((draft, _) => draft.ToString() == keys[1] ? "No" : "", fine, new() { ImportId = keys[1], SameAs = keys[2] }, new() { ImportId = keys[2], AccountId = card.ToString() }).Keys);
        Assert.Equal(["answers[0].owners", "answers[1].account_id", "answers[2].account_id"], Check(None, new() { ImportId = keys[0], NewAccount = new() { Name = "New" } },
            new() { ImportId = keys[1], SameAs = keys[1] }, new() { ImportId = keys[2], AccountId = everyday.ToString() }).Keys);
    }

    [Fact]
    public void Two_different_full_numbers_cannot_be_said_to_be_one()
    {
        ImportPlanAccount[] asked = [Account(true), Account(true)];
        var keys = asked.Select(ImportAnswers.Key).ToArray();
        ImportAccountAnswer[] answers = [new() { ImportId = keys[0], NewAccount = new() { Owners = { new AccountOwner() } } }, new() { ImportId = keys[1], SameAs = keys[0] }];

        Assert.Equal(["answers[1].account_id"], ImportAnswers.Check(asked, answers, [], (_, _) => "", (_, _) => true).Keys);
    }

    [Theory]
    [InlineData("CreditCard", "-2,653.26", false, -2653_26L)]
    [InlineData("CreditCard", "2,653.26", false, -2653_26L)]
    [InlineData("Mortgage", "-10", true, 10_00L)]
    [InlineData("Transaction", "-10", false, -10_00L)]
    [InlineData("Transaction", "", false, null)]
    public void The_latest_balance_is_asked_for_when_no_file_gives_it_and_owed_with_or_without_a_minus(string kind, string typed, bool inCredit, long? cents)
    {
        var account = Account(true);
        account.OpeningKnown = false;
        var key = ImportAnswers.Key(account);
        var fields = new Dictionary<string, StringValues> { [$"name_{key}"] = "New", [$"kind_{key}"] = kind, [$"owners_{key}"] = Alex, [$"latest_{key}"] = typed };
        if (inCredit) fields[$"credit_{key}"] = "true";
        var errors = new Dictionary<string, string>();

        var read = ImportsTogether.Read(account, new FormCollection(fields), [], errors);

        Assert.Equal((cents, cents is null), (read.HasLatestBalanceCents ? read.LatestBalanceCents : null, errors.ContainsKey($"latest_{key}")));
        Assert.Equal(cents is null, ImportAnswers.Check([account], [new() { ImportId = key, NewAccount = read }], [], (_, _) => "", (_, _) => false).ContainsKey("answers[0].latest_balance_cents"));
    }

    [Theory]
    [InlineData(-1L, AccountKind.CreditCard)]
    [InlineData(-50_000_00L, AccountKind.Mortgage)]
    [InlineData(0L, AccountKind.Transaction)]
    [InlineData(null, AccountKind.Transaction)]
    public void What_is_owed_is_taken_for_a_card_or_a_loan(long? latest, AccountKind kind)
    {
        Assert.Equal(kind, ImportsTogether.Guess(AccountKind.Unspecified, latest));
        Assert.Equal(AccountKind.Savings, ImportsTogether.Guess(AccountKind.Savings, latest));
    }

    [Theory]
    [InlineData("answers[0].latest_balance_cents", "latest_a")]
    [InlineData("answers[0].owners", "owners_a")]
    [InlineData("answers[1].account_id", "into_b")]
    [InlineData("answers[1].last_four", "name_b")]
    [InlineData("answers[7].name", "answers[7].name")]
    [InlineData("category_id", "category_id")]
    public void What_the_api_refuses_is_said_beside_the_field(string field, string shown) =>
        Assert.Equal(shown, ImportsTogether.FieldOf(field, new() { Answers = { new ImportAccountAnswer { ImportId = "a" }, new ImportAccountAnswer { ImportId = "b" } } }));

    [Fact]
    public void A_words_answer_follows_the_word_when_the_files_change()
    {
        var form = new FormCollection(new Dictionary<string, StringValues> { ["word_0"] = "Shopping", ["category_0"] = "x", ["word_1"] = "Fuel", ["category_1"] = "y" });
        Assert.Equal("y", ImportsTogether.ChosenFor(form, "Fuel"));
        Assert.Null(ImportsTogether.ChosenFor(form, "Income"));
    }

    [Fact]
    public void Everything_that_goes_with_the_files_is_named_and_counted()
    {
        var import = new Import { Id = "a", State = ImportState.Confirmed, TransactionCount = 4, CategorisedCount = 3, TransferCount = 2, SplitCount = 1, NotedCount = 1 };
        Assert.Equal("3 have a category, 2 are one side of a transfer, 1 is split and 1 has a note", ImportWords.Lost([import]));

        Action<Import>[] changes = [i => i.TransactionCount++, i => i.CategorisedCount++, i => i.TransferCount++, i => i.SplitCount++, i => i.NotedCount++, i => i.ReconciledCount++];
        foreach (var change in changes)
        {
            var other = import.Clone();
            change(other);
            Assert.NotEqual(ImportBatch.Token([import]), ImportBatch.Token([other]));
        }
    }

    [Theory]
    [InlineData(20)]
    [InlineData(21)] // one too many still arrives, to be told so
    public async Task Twenty_files_fit_in_one_form(int files)
    {
        var body = new StringBuilder();
        for (var i = 0; i < files; i++) body.Append(CultureInfo.InvariantCulture, $"--b\r\nContent-Disposition: form-data; name=\"content\"; filename=\"{i}.csv\"\r\n\r\nx\r\n");
        var context = new DefaultHttpContext();
        (context.Request.Method, context.Request.ContentType, context.Request.Body) = ("POST", "multipart/form-data; boundary=b", new MemoryStream(Encoding.UTF8.GetBytes(body + "--b--\r\n")));

        var form = await new FormFeature(context.Request, new FormOptions { ValueCountLimit = UploadLimit.MaxParts }).ReadFormAsync(TestContext.Current.CancellationToken);

        Assert.Equal(files, form.Files.Count);
    }

    [Fact]
    public void Only_importing_may_take_minutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(10), ProsperaApiClient.LimitOf("v1/imports:prepare"));
        Assert.Equal(TimeSpan.FromSeconds(100), ProsperaApiClient.LimitOf("v1/accounts"));
    }

    [Theory]
    [InlineData(null, CategorySource.Rule, false)]
    [InlineData("x", CategorySource.Bank, false)]
    [InlineData("x", CategorySource.Rule, true)]
    [InlineData("x", CategorySource.Person, true)]
    public void What_only_the_bank_sorted_may_still_be_a_transfer(string? category, CategorySource by, bool isSorted) =>
        Assert.Equal(isSorted, PaymentLinker.IsSorted(new() { Description = "", MatchText = "", CategoryId = category is null ? null : Guid.NewGuid(), CategorisedBy = by }));
}
