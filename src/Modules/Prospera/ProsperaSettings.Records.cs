using Prospera.Server.Imports;
using Prospera.Server.Web;

namespace Prospera.Server;

/// <summary>Importing, accounts, shares, lists, assistants, and what is kept for how long.</summary>
internal static partial class ProsperaSettings
{
    private const string StartingAgain = "Starting again";

    // Importing

    /// <summary>
    /// Never fewer than three: a purchase the bank moved by more days than this is saved twice without a word when the file has no balance. Never a week: what is
    /// paid weekly would be asked about at every import. What a bank's own id decides isn't here, as either way it could drop a purchase or save it twice.
    /// </summary>
    public static readonly Setting<int> DuplicateDays = Homes(Setting.Number("prospera.duplicate_days", "Prospera:DuplicateDays", "Ask about repeats this far apart",
        "When a file has the same amount as something already in the account, this close to it, it may be a repeat, and is left out unless you tick it. More days ask more often.", 3, ImportPlanner.AroundDays, 6)) with { Measure = "days", Group = Importing };

    // Never between two and four, when the backup is made.
    public static readonly Setting<TimeOnly> FeedsAt = Homes(Setting.TimeOfDay("prospera.feeds_at", "Prospera:FeedsAt", "Fetch from banks at",
        "Once a day, for the accounts that a bank feed reads. It can start up to twenty minutes later.", new(6, 0), new(4, 0), new(22, 0))) with { Group = Importing };

    public static readonly Setting<bool> ShowPending = Homes(Setting.Flag("prospera.show_pending", "Prospera:ShowPending", "Show pending payments",
        "What your bank has and hasn’t settled yet, on Transactions and on the account, with what the account comes to after them. Nothing else counts them.", true)) with { Group = Importing };

    public static readonly Setting<bool> SuggestCategories = Homes(Setting.Flag("prospera.suggest_categories", "Prospera:SuggestCategories", "Suggest your bank feed’s category",
        "For a payment that none of your rules sorts. It only counts once you accept it.", true)) with { Group = Importing };

    // Accounts and shares

    public static readonly Setting<int> OldValuation = Homes(Setting.Number("prospera.old_valuation", "Prospera:OldValuation", "Values you set yourself are old after",
        "For what you value yourself, such as a house or super. Older than this, the value is marked as old.", 90, 30, 365)) with { Measure = "days", Group = Accounts, Everyday = true };

    public static readonly Setting<int> PriceFresh = Homes(Setting.Number("prospera.price_fresh", "Prospera:PriceFresh", "Share prices are old after",
        "Five outlasts Easter and Christmas. With one, every Monday's are old.", 5, 1, 31)) with { Measure = "days", Group = Accounts };

    public static readonly Setting<int> RecordsQuiet = Homes(Setting.Number("prospera.records_quiet", "Prospera:RecordsQuiet", "An account may be quiet for",
        "Prospera never says sooner than this that an account's transactions may be missing, however busy it is. Forecasts go by it too.", 7, 3, 14)) with { Measure = "days", Group = Accounts };

    public static readonly Setting<int> RecordsLookBack = Homes(Setting.Number("prospera.records_look_back", "Prospera:RecordsLookBack", "Look back this far for what's usual",
        "The longest an account went without a transaction in these days is what's usual for it. Longer than that, and some may be missing.", 91, 45, 182)) with { Measure = "days", Group = Accounts };

    /// <summary>One day has nothing between it and another, so two at least.</summary>
    public static readonly Setting<int> RecordsFewest = Homes(Setting.Number("prospera.records_fewest", "Prospera:RecordsFewest", "Days with transactions needed to know what's usual",
        "With fewer, Prospera can't tell what's usual for an account, and allows it the days set for one with hardly any.", 3, 2, 6)) with { Measure = "days", Group = Accounts };

    public static readonly Setting<int> RecordsUnknown = Homes(Setting.Number("prospera.records_unknown", "Prospera:RecordsUnknown", "An account with hardly any transactions may be quiet for",
        "Longer than this without one, and Prospera says that some may be missing.", 35, 17, 70)) with { Measure = "days", Group = Accounts };

    /// <summary>
    /// In hundredths of a percent, as the engine has rates. Never under 0.05%: what the interest shows can be out by that much itself.
    /// </summary>
    public static readonly Setting<int> PaidRateFits = Homes(Setting.Number("prospera.paid_rate_fits", "Prospera:PaidRateFits", "A savings rate no longer fits when it's out by",
        "Prospera works out what a savings account has paid from its interest. When that is this far from the rate you entered, the account and Needs a look say so. While a rate keeps moving, Needs a look says it again each time it has moved five times this. 10 is 0.10% a year.", 10, 5, 100)) with { Measure = "hundredths of a percent", Group = Accounts };

    public static readonly Setting<string> WorthRange = Screens(Setting.Choice("prospera.worth_range", "Prospera:WorthRange", "Net worth over time opens on", "The other periods are still a tap away.",
        "1-year", [.. WorthPeriods.All.Select(p => (p.Slug, p.Name))])) with { Cookie = "prospera.worth-range", Group = Accounts, Everyday = true };

    /// <summary>Someone's own, with none for the home: it is only how they look at it. The page's menu keeps it for the screen (<see cref="FlowPeriods.Save"/>).</summary>
    public static readonly Setting<string> FlowOpens = Setting.Choice("prospera.flow_opens", null, "Money flow opens on", "Choosing another in the menu on Money flow changes it for that screen.",
        FlowPeriods.All[0].Slug, [.. FlowPeriods.All.Select(p => (p.Slug, p.Name))]) with { Highest = SettingLevel.Person, Lowest = SettingLevel.Device, Cookie = "prospera.flow-period", Group = Accounts };

    /// <summary>As <see cref="FlowOpens"/> is: someone's own, and the page's switch keeps it for the screen (<see cref="FlowDrawn"/>).</summary>
    public static readonly Setting<string> FlowWays = Setting.Choice("prospera.flow_ways", null, "Money that came back, on Money flow", "Net draws only the difference. Both ways draws what went and what came back. The switch on Money flow changes it for that screen.",
        FlowDrawn.Net, [(FlowDrawn.Net, "Net"), (FlowDrawn.Both, "Both ways")]) with { Highest = SettingLevel.Person, Lowest = SettingLevel.Device, Cookie = "prospera.flow-ways", Group = Accounts };

    public static readonly Setting<string> SharesPeriod = Screens(Setting.Choice("prospera.shares_period", "Prospera:SharesPeriod", "Gains on shares open on", "The other periods are still a tap away.",
        "all", [.. ShareText.Periods.Select(p => (p.Slug, p.Name))])) with { Cookie = "prospera.shares-period", Group = Accounts };

    /// <summary>The screen's cookie is the one it had before this was a setting.</summary>
    public static readonly Setting<string> AccountsBy = Screens(Setting.Choice("prospera.accounts_by", "Prospera:AccountsBy", "Accounts grouped by", "Each screen remembers its own once somebody chooses there.",
        "kind", [.. AccountsAddress.Choices.Select(c => (AccountsAddress.Key(c.By), c.Label))])) with { Cookie = AccountsAddress.CookieName, Group = Accounts, Everyday = true };

    // Lists

    public static readonly Setting<int> TransactionsShown = Own(Setting.Number("prospera.transactions_shown", "Prospera:TransactionsShown", "Transactions shown at first",
        "And how many more each time you ask for more.", 50, 10, 200)) with { Measure = "transactions", Group = Lists };

    public static readonly Setting<int> ChangesShown = Own(Setting.Number("prospera.changes_shown", "Prospera:ChangesShown", "Past changes shown at first",
        "On the list of what was changed, and how many more each time.", 25, 10, ChangeFilter.Most)) with { Measure = "changes", Group = Lists };

    public static readonly Setting<int> RulesShown = Own(Setting.Number("prospera.rules_shown", "Prospera:RulesShown", "Rules shown at first",
        "And how many more each time you ask for more.", 25, 10, 200)) with { Measure = "rules", Group = Lists };

    public static readonly Setting<int> ImportRowsShown = Own(Setting.Number("prospera.import_rows_shown", "Prospera:ImportRowsShown", "Rows of a bank file on a page",
        "When you check a file before it's imported. Your ticks on every page count.", 100, 10, 200)) with { Measure = "rows", Group = Lists };

    public static readonly Setting<string> TransactionsOrder = Screens(Setting.Choice("prospera.transactions_order", "Prospera:TransactionsOrder", "Order of transactions", "On the Transactions page. Files you export stay newest first.",
        "newest", [("newest", "Newest first"), ("oldest", "Oldest first")])) with { Cookie = "prospera.transactions-order", Group = Lists };

    // Assistants

    /// <summary>What someone agreed to has its end written down with it, so no change reaches it.</summary>
    public static readonly Setting<int> AgreementLasts = Homes(Setting.Number("prospera.agreement_lasts", "Prospera:AgreementLasts", "Ask again about AI assistants after",
        "Each person's yes to them lasts this long. One that's been given already ends when that person was told it would.", 90, 1, 365)) with { Measure = "days", Group = Assistants };

    // Starting again

    /// <summary>A copy's end is written down as it's made, so a change deletes nothing sooner.</summary>
    public static readonly Setting<int> CopiesKeptFor = Homes(Setting.Number("prospera.kept_copies_for", "Prospera:KeptCopiesFor", "After “Start again”, keep what was cleared for",
        "Until then it can all be put back. After that it's deleted for good. A copy that's there already keeps the date it was given.", 7, 1, 30)) with { Measure = "days", Group = StartingAgain };

    public static readonly Setting<int> CopiesKept = Homes(Setting.Number("prospera.kept_copies", "Prospera:KeptCopies", "Most copies kept of what “Start again” cleared",
        "With this many, Prospera can't be cleared again until one's time is over. Fewer never deletes a copy that's there.", 3, 1, 5)) with { Measure = "copies", Group = StartingAgain };

    // Whoever runs Foyer's

    /// <summary>
    /// The form and the call are worked out from it. As text a file is a third longer again, and Kestrel takes 30 MB at most: so ten is what's sure to get through.
    /// </summary>
    public static readonly Setting<int> ImportSize = Runs(Setting.Size("prospera.import_size", "Prospera:ImportSize", "Largest bank file", "A bigger one is refused. All those of one upload can come to 40 MB.", 5 << 20, 1 << 20, 10 << 20));

    /// <summary>What's ticked is in the page's address, a letter for every six rows and twice over, and that has no room for more than these.</summary>
    public static readonly Setting<int> ImportRows = Runs(Setting.Number("prospera.import_rows", "Prospera:ImportRows", "Most rows in a bank file", "One with more is refused.", 20_000, 1_000, 20_000)) with { Measure = "rows" };

    /// <summary>Each becomes a draft, and no more than <see cref="DraftChoice.MaxDrafts"/> are looked at together.</summary>
    public static readonly Setting<int> ImportAccounts = Runs(Setting.Number("prospera.import_accounts", "Prospera:ImportAccounts", "Most accounts in a bank file", "One with more is refused.", 20, 5, DraftChoice.MaxDrafts)) with { Measure = "accounts" };

    public static readonly Setting<int> DraftsKept = Runs(Setting.Number("prospera.drafts_kept", "Prospera:DraftsKept", "Keep an uploaded file for",
        "One that isn't imported by then is deleted. It counts for those waiting now too.", 24, 1, 72)) with { Measure = "hours", Takes = Takes.NextRound };

    public static readonly Setting<int> DraftsLook = Runs(Setting.Number("prospera.drafts_look", "Prospera:DraftsLook", "Look for uploaded files to delete every",
        "One past its time can't be opened meanwhile.", 10, 1, 60)) with { Measure = "minutes", Takes = Takes.NextRound };

    public static readonly Setting<int> CallsKept = Runs(Setting.Number("prospera.calls_kept", "Prospera:CallsKept", "Keep what AI assistants asked for",
        "The list people see of what an assistant looked at. Fewer deletes the older ones for good.", 90, 30, 365)) with { Measure = "days", Takes = Takes.NextRound };

    /// <summary>Never shorter than a page is left open on a phone: what is forgotten could be saved twice.</summary>
    public static readonly Setting<int> SentFormsKept = Runs(Setting.Number("prospera.sent_forms", "Prospera:SentForms", "Remember which forms were sent for",
        "So that one sent again isn't saved twice. Nothing of what was typed is kept.", 60, 30, 365)) with { Measure = "days", Takes = Takes.NextRound };

    public static readonly Setting<int> SentAnswers = Runs(Setting.Number("prospera.sent_answers", "Prospera:SentAnswers", "Sent forms whose next page is remembered",
        "One sent again opens the page it led to the first time. A forgotten one goes back to the form's page, and isn't saved twice either.", 1_000, 100, 10_000)) with { Measure = "forms" };

    public static readonly Setting<int> SentAnswersFor = Runs(Setting.Number("prospera.sent_answers_for", "Prospera:SentAnswersFor", "Remember a sent form's next page for",
        "After that, one sent again goes back to the form's page. It isn't saved twice either.", 12, 1, 72)) with { Measure = "hours" };

    /// <summary>Two at most: the container has 1.5 GB for all of Foyer, and a large one takes a good part of it.</summary>
    public static readonly Setting<int> ExportsAtOnce = Runs(Setting.Number("prospera.exports_at_once", "Prospera:ExportsAtOnce", "Excel files made at once", "More take more memory. The next waits its turn.", 1, 1, 2)) with { Measure = "files" };

    public static readonly Setting<TimeSpan> ExportsWait = Runs(Setting.Duration("prospera.exports_wait", "Prospera:ExportsWait", "Wait to make an Excel file",
        "After this, whoever asked is told that Prospera is busy.", TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(120)));

    public static readonly Setting<int> OwnApiTries = Runs(Setting.Number("prospera.own_api_tries", "Prospera:OwnApiTries", "Most tries at reading every transaction",
        "When some are changed while they're read. After that the file says that one may be missing.", 3, 1, 5)) with { Measure = "times" };

    /// <summary>The Transactions page asks for as many as <see cref="TransactionFilter.Most"/> at once.</summary>
    public static readonly Setting<int> PageMost = Runs(Setting.Number("prospera.page_most", "Prospera:PageMost", "Most transactions in one answer", "Whatever asks for more is refused.", 1_000, TransactionFilter.Most, 2_000)) with { Measure = "transactions" };

    public static readonly Setting<int> ChangesPage = Runs(Setting.Number("prospera.changes_page", "Prospera:ChangesPage", "Changes in one answer", "When a list of what was changed is read.", 50, 20, 100)) with { Measure = "changes" };

    private static IReadOnlyList<Setting> Records =>
    [
        DuplicateDays, FeedsAt, ShowPending, SuggestCategories, OldValuation, PriceFresh, RecordsQuiet, RecordsLookBack, RecordsFewest, RecordsUnknown, PaidRateFits, WorthRange, FlowOpens, FlowWays, SharesPeriod, AccountsBy, CopiesKeptFor, CopiesKept,
        TransactionsShown, ChangesShown, RulesShown, ImportRowsShown, TransactionsOrder, AgreementLasts,
        ImportSize, ImportRows, ImportAccounts, DraftsKept, DraftsLook, CallsKept, SentFormsKept, SentAnswers, SentAnswersFor, ExportsAtOnce, ExportsWait, OwnApiTries, PageMost, ChangesPage,
    ];
}
