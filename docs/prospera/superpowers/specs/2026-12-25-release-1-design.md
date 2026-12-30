# Release 1: where we are now

**Date:** 2026-12-25. **Parent:** [overall design](2026-12-25-prospera-design.md).
Lines marked **(call)** are the author's decisions.

## Outcome

Both people sign in, set up their accounts, import bank files, categorise transactions, and see net worth now and over time, for each person and the household.

**Not in this release:** budgets, recurring bills, split transactions, forecasting, tax, goals, bank feeds.

## People

- A person is created the first time someone with the `member` role signs in, using their token's display name. They are identified by issuer and subject (`oid` when present, otherwise `sub`).
- A person can be added before their first sign-in, so accounts can be assigned to them. At first sign-in, someone with no linked person is asked "Which of these is you?", with unlinked people and "I'm new" as the choices. Names are never matched automatically **(call)**.
- Both people have the same rights. People can be renamed. A person who owns no accounts and has no sign-in can be deleted.
- **Fixing a wrong choice:** the People page can unlink a sign-in from a person. That sign-in is asked again next time **(call)**.

## Accounts

| Kind | Balance comes from |
|---|---|
| Transaction, savings, offset, credit card | Opening balance plus transactions |
| Mortgage, car loan, other loan | Opening balance plus transactions, or recorded values |
| Super, shares, property, vehicle, other asset, other debt | The latest recorded value |

- **Fields:** name, institution, kind, last four digits (optional), balance source, opening date and balance, closed date.
- The balance source is chosen at creation and fixed once the account has transactions or values.
- **Opening balance** is the balance at the start of the opening date. Transactions dated before that are rejected in the import preview, with the choice to move the opening date back and enter the balance at that earlier date.
- **Ownership:** each account has one or more owners whose shares total 100%, stored in basis points. New joint accounts start at 50/50. Changing shares applies to all history **(call)**; dated ownership can be added if a real case needs it.
- Share amounts are rounded down towards zero to a cent. Leftover cents go to the owner with the largest share, or to the earliest-created person when shares tie, so people always add up to the household.
- **Closing** an account needs a zero balance. It keeps its history and leaves the default lists. Nothing on a closed account can be changed, and its imports cannot be undone, until it is reopened. Only an account with no transactions or values can be deleted.

### Recorded values and statement balances

- For a value-based account, a recorded value is its balance from that date until the next one.
- For a transaction-based account, a recorded balance is a check: the page shows the statement balance, the calculated balance and the difference. It never changes the calculated balance.
- One value per account per date; recording again replaces it.

## Transactions

- **Fields:** account, date, amount, description, category (optional), note, and where it came from (import or manual).
- Imported date, amount and description cannot be edited. Category and note can. Manual transactions can be edited and deleted.
- **List filters:** person, account, category, uncategorised, date range, text. Newest first, 50 per page.
- With a person filter, amounts are shown in full with the owner's label, not multiplied by their share.

### Transfers

- A transfer links exactly two transactions in different accounts, with opposite amounts. Linked transactions carry no category and count as neither income nor spending.
- Prospera suggests pairs with opposite amounts dated within three days of each other. The user confirms them, one at a time or all together. A transaction in more than one possible pair is excluded from "confirm all".
- **To or from a value-based account (call):** super, shares, property and value-tracked loans have no transactions to pair with. A single transaction can instead be marked as a transfer to or from one of those accounts. It then carries no category and counts as neither income nor spending. It does not change that account's recorded value; the page offers to record a new one.
  Since [shared spending](2026-12-26-shared-spending-design.md), any other account can be named, also one with transactions whose
  other side isn't here yet; and Prospera links a payment by itself when it is certain.
- A transfer of either form can be unlinked, unless an account whose transactions it links is closed: a closed account refuses every change, so reopen it first. Undoing an import that is linked to a closed account is refused for the same reason.

## Categories and rules

- A category has a name, a group and a kind: income or spending. A starter Australian household set is created once in an empty database and can be edited.
- Categories in use are archived, not deleted.
- **A rule** says: when the description contains this text (ignoring case and repeated spaces), and optionally the account is this one, use this category. Rules have an order; the first match wins.
- Rules run on import, and on request over uncategorised transactions. They never replace a category that a person chose.
- After someone categorises a transaction, the page offers to make a rule from its description.

## File import

**Formats:** CSV, OFX and QIF. **Limits:** 5 MB and 20,000 rows, unless set otherwise. One upload is one file; a file holding several accounts becomes one draft each. The file comes first, and the account is read from it or asked for: see [the import design](2026-12-26-import-design.md).

1. **Upload.** The file is parsed and held as a draft. A draft can be used for 24 hours unless set otherwise: after that it is refused, and its content is deleted within ten minutes.
2. **Preview.** Rows are shown as new, already imported, possible duplicate, or problem. For CSV the column mapping can be changed here.
3. **Confirm.** New rows are ticked and can be unticked; possible duplicates start unticked. The ticked rows are saved in one database transaction, and the number left out is stated. A new row left out is offered again by a later import; a possible duplicate left out is remembered. Rules then run. Problem rows are never saved, and the count is stated.

- **CSV mapping:** date, description, and either one amount column or debit and credit columns; optional balance; header or no header; date format; whether to flip signs. Prospera guesses it, and saves it on the account when an import is confirmed. Dates that could be read two ways default to day first.
- **OFX:** both the older SGML form and XML. The bank's transaction id (`FITID`) is the identity.
- **QIF:** bank and credit card sections, day first.
- Text is read as UTF-8, falling back to Windows-1252.
- **Account numbers in descriptions (call):** before anything is shown or saved, a BSB (`123-456`) is removed and any run of six or more digits, spaces and hyphens between them allowed, is reduced to its last four digits. Dates are left alone. Matching, rules and search use the reduced text.
- **Balances in the file (call):** a CSV balance column or an OFX closing balance is used only as a check. An OFX closing balance counts only when its date (`DTASOF`) is neither before the file's last transaction nor after the end of its period (`DTEND`), or, when the file gives no period, when it is the last transaction's date. Any file balance is left out when a row dated in the future was dropped. The preview compares it with the balance Prospera would have after the import and shows any difference. If the rows' running balances do not follow in either file order, the CSV check is left out. For an account's first import, the preview offers the opening balance the file implies. File balances are never saved as recorded balances.

### Already imported

- With a `FITID`: same account and same id. When one file repeats an id with a different date, amount or description, the id can't be relied on: those rows are matched and saved by their content, as if they had none, so none is lost. An exact repeat within the file is passed over, and the preview says so.
- Without one: same account, date, amount and normalised description. Identical rows are counted. If a file has three and Prospera has two, one is new. Overlapping exports are therefore safe, and two identical coffees on one day are both kept.
- **Possible duplicate:** a new row with the same amount as an existing transaction in that account within three days (up to six where the home asks for more), when that transaction is not itself matched to another row in the file. It is unticked by default. This covers manual entries and a bank rewording a pending transaction. A CSV after an OFX, or the reverse, with the same words is already imported.

### Removing an import

Any confirmed import can be removed, however old; see [the import design](2026-12-26-import-design.md). The import's record stays,
marked as removed.

## Net worth

- **Overview** shows the household total, then each person, with assets and debts. Every figure opens the accounts behind it.
- **History** has a point for each month end plus today, over 1 year, 5 years or all time. It is calculated from balances and not stored **(call)**.
- An account counts from its opening date, or first recorded value, to its closing date. The chart marks months when an account was added, because the step is not a real change in wealth.
- A value older than 90 days, or as many as the home chose, is labelled with its date.
- **Money in and out:** this month and last month by category, excluding transfers, with uncategorised shown separately. A person's figures here use their account shares.

## Change record

- Every change to people, accounts, ownership, recorded values, imports (confirm and undo), rules, manual transactions and transfers records who, when, which record, and each changed field's old and new value. It is written in the same database transaction as the change and cannot be edited.
- Categorising transactions is not recorded. File contents never are.
- `/changes` lists the record, newest first. Each account page links to its own changes.

## Signing in again

- A session lasts as long as the Entra token, usually about an hour, and never more than 12 hours. No refresh token is stored **(call)**.
- When it has ended, opening a page signs in again through Entra and returns to that page. A form sent after it ended saves nothing, signs in, and returns to the form's page with "You were signed out, so that change wasn't saved." Import drafts survive.

## Pages

`/` overview, `/accounts`, `/accounts/{id}`, `/transactions`, `/transfers`, `/import`, `/categories`, `/people`, `/changes`. All work on a phone and on a desktop. The builder makes a design reference in `docs/design/` before the pages (ARCH-072). It keeps Mise's page structure and has its own look; work does not wait for approval of it **(call)**. Colours are defined only in the token file (ARCH-071). Debts and falls are never shown by colour alone.

## API

Package `prospera.v1`; services `PeopleService`, `AccountService`, `TransactionService`, `CategoryService`, `ImportService`, `NetWorthService`, `ChangeService`. Money fields are `int64` named `*_cents`; dates are `google.type.Date`. Lists of transactions are paged. Uploads are a `bytes` field, so they use the same contract.

## Errors

- Invalid input returns field-level errors, shown beside the field with what was typed kept.
- Two people editing the same record: the later save is refused with "changed since you opened it", using a version on each editable record.
- A failed import saves nothing.
- Pages for errors never show internal details.

## Testing

- **Unit:** money and share rounding, each file parser, duplicate counting, transfer suggestions, account-number reduction, rule matching, net worth by date.
- **Integration:** real PostgreSQL through Testcontainers. Every service, access refused without the role, overlapping imports, two imports of one file at once, undo (including a moved opening date), the change record, an expired token.
- **End to end:** first sign-in to net worth; import with a mapping change; categorise and create a rule; the import journey without JavaScript.
- Test files are invented, never real bank data. Whether tests passed is answered by Meridian only.

## Done when

- Both views add up to the same household total for any date.
- Importing the same file twice adds nothing the second time.
- All three test tiers have a Meridian PASS verdict.
- The image builds and starts against an empty PostgreSQL database.

Without a Meridian verdict the tiers are reported as having none.

Going live on the web is a separate step. It needs the Entra app, MFA, DNS and proxy, an encrypted volume, and a tested backup restore.
