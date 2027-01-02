using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Assistant;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Transactions;

namespace Prospera.UnitTests;

/// <summary>What an assistant's request can read, from the model its context has and the SQL that makes. The integration tests have the answers themselves.</summary>
public sealed class SightTests
{
    private static readonly Guid Alex = Guid.NewGuid(), Sam = Guid.NewGuid(), Kim = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Only imports, feeds, reconciling, forms, history and the like. An assistant's answers need none of them.</summary>
    private static readonly string[] Hidden =
    [
        "AccountCsvMappingEntity", "AccountNumberEntity", "AccountNumberKeyEntity", "AssistantAgreementEntity", "AssistantCallEntity", "BankCategoryEntity", "BillReminderEntity", "CalendarHiddenCategoryEntity", "ChangeEntity", "ChangedFieldEntity",
        "FeedBankEntity", "FeedConnectionEntity", "FeedIdEntity", "FeedLeftOutEntity", "FeedPaceEntity", "FeedPendingEntity", "FeedTurnEntity", "HomePersonRow", "HouseholdMovesEntity", "ImportAnswerEntity", "ImportEntity", "ImportFileEntity",
        "ImportGivenIdEntity", "ImportRecognisedEntity", "KeptRowEntity", "KeptTableEntity", "LinkLotEntity", "MovementWordEntity", "ReconciliationEntity", "ReconciliationTickEntity", "RecurringDismissalEntity", "RuleCountEntity", "SentFormEntity", "ShareReportEntity",
        "ShareReportNumberEntity", "ShareReportRecognisedEntity", "StartAgainEntity",
    ];

    private static ProsperaDbContext Context(Sight? sight)
    {
        var db = new ProsperaDbContext(new DbContextOptionsBuilder<ProsperaDbContext>().UseNpgsql("Host=unused").Options);
        if (sight is not null) db.Narrow(sight);
        return db;
    }

    private static Agreement Of(Guid person, bool agrees, bool signsIn = true) => new(person, "", agrees ? Now.AddDays(1) : Now, signsIn);

    [Fact]
    public void Each_person_decides_whether_theirs_is_let_in_and_whether_others_see_what_is_theirs()
    {
        IReadOnlyList<Agreement> household = [Of(Alex, true), Of(Sam, false), Of(Kim, true)];
        Assert.Equal(new[] { Alex, Kim }.Order(), household.SightOf(Alex, Now)!.People);
        Assert.Null(household.SightOf(Sam, Now));
        Assert.Null(household.SightOf(null, Now));
        // Whoever has no sign-in can't have agreed, whatever is stored.
        Assert.Equal([Alex], ((IReadOnlyList<Agreement>)[Of(Alex, true), Of(Sam, true, signsIn: false)]).SightOf(Alex, Now)!.People);
    }

    [Fact]
    public void An_account_is_seen_for_its_owners_and_for_everyone_when_all_its_owners_agree()
    {
        var sight = new Sight(Alex, [Kim]);
        Assert.True(sight.Sees([Alex]) && sight.Sees([Alex, Sam]) && sight.Sees([Kim]));
        Assert.False(sight.Sees([Sam]) || sight.Sees([Sam, Kim]) || sight.Sees([]));
    }

    [Fact]
    public void What_is_remembered_is_shared_only_by_those_who_see_the_same()
    {
        Assert.Equal(new Sight(Alex, [Sam, Alex]), new Sight(Alex, [Sam]));
        Assert.Equal(new Sight(Alex, [Sam, Alex]).GetHashCode(), new Sight(Alex, [Sam]).GetHashCode());
        // Kim sees no account that Alex and Sam have together, unless both agree. Alex always does.
        Assert.NotEqual(new Sight(Alex, [Kim]), new Sight(Kim, [Alex]));
        Assert.NotEqual(new Sight(Alex, []), new Sight(Alex, [Sam]));
    }

    /// <summary>A new table is hidden until somebody says whose its rows are.</summary>
    [Fact]
    public void Every_table_is_narrowed_or_is_the_whole_households()
    {
        using var db = Context(new(Alex, []));
        var types = db.Model.GetEntityTypes().Where(t => !t.IsOwned()).ToList();
        Assert.Equal(ProsperaDbContext.Everyones.Select(t => t.Name).Order(), types.Where(t => !Filters(t).Any()).Select(t => t.ClrType.Name).Order());
        Assert.Equal(Hidden.Order(), types.Where(t => Filters(t).Any(f => f.Expression!.Body.ToString() == "False")).Select(t => t.ClrType.Name).Order());
    }

    /// <summary>What narrows it. Whose home a row is, everyone goes by.</summary>
    private static IEnumerable<Microsoft.EntityFrameworkCore.Metadata.IQueryFilter> Filters(Microsoft.EntityFrameworkCore.Metadata.IReadOnlyEntityType type) => type.GetDeclaredQueryFilters().Where(f => f.Key == ProsperaDbContext.OfSight);

    [Fact]
    public void People_read_everything_as_they_did()
    {
        using var narrowed = Context(new(Alex, []));
        using var db = Context(null);
        Assert.All(db.Model.GetEntityTypes(), t => Assert.Empty(Filters(t)));
        Assert.DoesNotContain("ANY", db.Accounts.ToQueryString(), StringComparison.Ordinal);
        Assert.Contains("ANY", narrowed.Accounts.ToQueryString(), StringComparison.Ordinal);
    }

    /// <summary>Every filter is one that the database can do, also from the inside of another query.</summary>
    [Fact]
    public void Every_filter_becomes_sql()
    {
        using var db = Context(new(Alex, []));
        var sql = typeof(SightTests).GetMethod(nameof(SqlOf), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        foreach (var type in db.Model.GetEntityTypes().Where(t => !t.IsOwned() && Filters(t).Any()))
        {
            Assert.Contains("WHERE", (string)sql.MakeGenericMethod(type.ClrType).Invoke(null, [db])!, StringComparison.Ordinal);
        }

        Assert.Contains("ANY", CategoryLines.Query(db, db.Transactions).ToQueryString(), StringComparison.Ordinal);
        // A transfer's sides, those with an account that isn't seen in a part of their own.
        var sides = new BudgetLines(db, new(new AssistantToolsTests.Usual())).Sides(db.Transactions).Where(t => t.AmountCents != 0)
            .GroupBy(t => new { Stretch = BudgetLines.WidthBucket(t.Date, new DateOnly[] { new(2026, 1, 1) }), t.AccountId, t.OtherAccountId, t.ForBudgetId }).Select(g => new { g.Key, Cents = g.Sum(t => t.AmountCents) }).ToQueryString();
        Assert.Equal(2, Regex.Count(sides, "UNION ALL"));
    }

    private static string SqlOf<T>(ProsperaDbContext db) where T : class => db.Set<T>().ToQueryString();

    [Fact]
    public void A_context_that_has_been_used_cant_be_narrowed_any_more()
    {
        using var db = Context(null);
        _ = db.Model;
        Assert.Throws<InvalidOperationException>(() => db.Narrow(new(Alex, [])));
    }

    /// <summary>The filters don't reach SQL that is written out, and can be turned off. Each place that does either is here, with why it may.</summary>
    [Fact]
    public void Nothing_else_goes_round_the_filters()
    {
        var module = Path.Combine(Root(), "src", "Modules", "Prospera");
        var files = Directory.EnumerateFiles(module, "*.cs", SearchOption.AllDirectories).Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin|Migrations)[\\/]")).Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f))).ToList();

        // What a narrowed context sees is read before there is anything to go by. A new rule goes after every other, and what a person is asked about one is for the person, whose number is kept.
        var round = files.Where(f => f.Name != "Sight.cs").Select(f => (f.Name, Regex.Count(f.Text, @"\bIgnoreQueryFilters\("))).Where(f => f.Item2 > 0).OrderBy(f => f.Name, StringComparer.Ordinal);
        Assert.Equal([("CategoryGrpcService.cs", 2), ("RuleQuestion.cs", 1)], round);
        // The candidates leave out by themselves what isn't seen, and the version is a number for all of it. Nothing marked for assistants reaches what goes straight through.
        Assert.Equal(["HouseholdVersion.cs", "StraightThrough.cs", "TransferCandidates.cs"],
            files.Where(f => Regex.IsMatch(f.Text, @"\b(SqlQuery|SqlQueryRaw|FromSql|FromSqlRaw|FromSqlInterpolated)\b")).Select(f => f.Name).Order(StringComparer.Ordinal));
        var candidates = files.Single(f => f.Name == "TransferCandidates.cs").Text;
        Assert.Equal(Regex.Count(candidates, "SqlQuery<"), Regex.Count(candidates, "db.IsNarrowed"));
    }

    /// <summary>However it was put down, a transfer with an account that isn't seen is with another budget, and is no spending.</summary>
    [Fact]
    public void A_transfer_with_an_account_that_isnt_seen_is_between_budgets()
    {
        var joint = Guid.NewGuid();
        var sharing = new Sharing(null, new Dictionary<Guid, Guid> { [joint] = BudgetEntity.JointId, [Sharing.Unseen] = Sharing.Unseen }, new Dictionary<Guid, DateOnly>(), new Dictionary<Guid, Guid>(), new Dictionary<Guid, Guid>(),
            new Dictionary<(Guid, Guid), long>());
        var scheme = new BudgetScheme(new() { Id = BudgetEntity.JointId, StartWeek = new(2026, 1, 5) }, sharing, [], new Dictionary<Guid, CategoryKind>());
        Assert.All([true, false], isIn => Assert.Equal(new Counted(LineKind.ContributionIn), scheme.OfTransfer(Sharing.Unseen, isIn, new(2026, 12, 1))));
        Assert.False(scheme.CanCoverAccount(Sharing.Unseen, new(2026, 12, 1)));
    }

    [Fact]
    public void A_what_if_is_seen_only_when_everything_in_it_is()
    {
        Guid own = Guid.NewGuid(), theirs = Guid.NewGuid(), first = Guid.NewGuid();
        Assert.True(IsSeen(new ScenarioChangeEntity { FromAccountId = own }));
        Assert.True(IsSeen(new ScenarioChangeEntity { SubjectId = own, PersonId = Alex }));
        Assert.False(IsSeen(new ScenarioChangeEntity { SubjectId = theirs, SubjectName = "Theirs" }));
        Assert.False(IsSeen(new ScenarioChangeEntity { ToAccountId = theirs }));
        Assert.False(IsSeen(new ScenarioChangeEntity { PaidFromAccountId = theirs }));
        Assert.False(IsSeen(new ScenarioChangeEntity { SuperAccountId = theirs }));
        Assert.False(IsSeen(new ScenarioChangeEntity { PersonId = Sam }));
        Assert.False(IsSeen(new ScenarioChangeEntity { Owners = { new() { PersonId = Sam } } }));
        // What an earlier change of it adds is its own.
        Assert.True(IsSeen(new() { Id = first }, new() { SubjectId = Prospera.Forecasting.ScenarioApplier.Part(first, "loan") }));

        bool IsSeen(params ScenarioChangeEntity[] changes) => ProsperaDbContext.IsSeen(new() { Name = "x", Changes = [.. changes] }, [Alex], [own], [own]);
    }

    private static string Root()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (at is not null && !File.Exists(Path.Combine(at.FullName, "Foyer.slnx"))) at = at.Parent;
        return at?.FullName ?? throw new InvalidOperationException("The repository isn't there.");
    }
}
