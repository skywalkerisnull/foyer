# Assistant access (MCP): design

The household wants to ask an AI assistant "can we afford this?" and "where are we heading?". Assistants speak the Model Context
Protocol (MCP). Mise has a server for it where the assistant can do everything its person can. Prospera holds a household's finances,
so here it starts from nothing and is given only what is listed.

**Changed 30 December 2026** ([ADR-0006](../../adr/0006-assistants-change-categories-and-rules.md)): each person decides for themselves (D1), and an assistant may also add and rename categories, and add rules (D9).
Signing in, the address `/mcp` and the settings are Foyer's now (its [ADR-0006](../../../adr/0006-what-an-assistant-may-do.md)): `Auth:AssistantScope` and `Auth:Assistants`, not the settings in D3.

## What can go wrong

1. **The figures leave the house.** Whatever a tool answers goes to the company behind the assistant. Prospera can't call it back.
2. **Text from outside gives orders.** Anyone who pays the household can write in a bank description. An assistant may obey it, and may
   have other tools, such as email or a browser, that could carry figures out. Prospera can't prevent that, only shrink what is there.
3. **An assistant does something nobody asked for.**
4. **A token is stolen or used elsewhere**, such as straight against `/v1`, which can change everything.
5. **One person's choice exposes the other.** Both see everything in Prospera, but a company's assistant is not one of them.

## Decisions

### Who may connect
- **D1. Each person decides for themselves**, under AI assistant on their profile. Their assistant works while they agree, and sees what is theirs and what is joint. What is only somebody else's is left out until they agree
  too, and each answer says that it isn't the whole household. It is narrowed in one place, before anything is worked out. Someone who is added later, or has no sign-in, hasn't agreed: theirs is left out. Stopping works at once, for
  one's own assistant and for what others' see. Unlinking a sign-in ends that person's agreement, and the change record says so.
- **D2. It ends.** Agreement lasts 90 days, or as many as the home had chosen when it was given, then has to be given again. The page says until when.
- **D3. A token of its own.** Assistants' tokens are for another audience (`Auth:AssistantAudience`) with a scope of their own (`Auth:AssistantScope`); in Entra ID, a second app registration
  that issues v2 tokens, so that issuer and `oid` match the person's sign-in. `/v1` and the pages refuse them, and `/mcp` refuses the pages' tokens. Without the setting, `/mcp`
  doesn't exist. The assistant's client id is a named setting, since Entra ID registers no clients by itself. Under the mock provider none of this
  protects anything, because it signs anyone in as anyone: invented data only until sign-in is real. Prospera doesn't start with both unless `Auth:InventedData` says that it is.
- **D4. Header only, never the cookie**, so no website can reach it through a signed-in browser. A person's sign-in must also be linked.

### What it can see
- **D5. Figures, not transactions.** Budgets, bills and income, goals, balances, net worth, spending by category, forecast and what-ifs. Single transactions are left out of the first version: descriptions
  are the main way in for other people's text, and spending by category answers most of what is asked.
- **D6. Answers are written field by field**, never the API's messages passed on. A field added to the API later doesn't reach an
  assistant until someone adds it here, and a test pins every field name.
- **D7. Never:** transactions, `match_text`, notes, the last four digits and institution of an account, imported files and their names, the change log, sign-ins, gross pay, salary packaging and tax lines
  (`tax_years`), employers' super contributions, and sentences the server wrote with amounts in them (a gap goes as its kind, never its message). Take-home pay is visible, as income, and gives a rough idea of pay before tax. The page says so.
- **D8. Bounds.** 12 months a request, one fixed limit on `/mcp` as a whole, and one forecast at a time for each person: another is refused as "busy", not queued. In the whole server one is worked out for
  assistants at a time, also when whoever asked has given up, so a page never waits for more than one. A request is at most 64 KB.

### What it can do
- **D9. Read, add and rename categories, and add rules. Nothing else.** The three methods for the changes are marked `[AssistantMayChange]`, need the person's own `prospera.change`, and are pinned by a test. A rule asks
  the person first, with how many payments already here it matches, which the assistant isn't told; it works on new payments only. Each change is in the change record with the assistant's name. No other tool changes, saves or deletes. This is held in the API, not only by leaving tools out: the assistant's bearer scheme itself gives the role `assistant`, never `member`, and
  the one `Member` policy that every service carries lets an assistant through only with the loopback secret and only on a marked method. Tests pin the marked list, try every
  other method over REST and native gRPC, and check that no method marked `[AssistantMayRead]` changes a row. (`ListBudgets` makes missing budgets today: that moves out of the read first.)
- **D10. It can try a what-if without saving it** (`try_what_if`): the changes are given in the call, to a new RPC that
  stores nothing. Pay changes aren't among them: a 1% rise would give the pay itself away.
- **D11. Every name is outside text.** Accounts, envelopes, bills, goals, categories and what-ifs go out by name, cut to 100 characters without control characters; the server's
  instructions say that they are data. This helps an assistant behave. It isn't a defence, which is why D5 and D9 exist. The page says that names go out, whatever was typed in them.

### What people can see
- **D12. Every call is recorded**: when, whose assistant, which tool, the dates asked about, how many rows, and whether it was refused. Never the
  figures. Both people see the whole list, a page at a time, with a count by day and tool. Kept 90 days unless set otherwise.
- **D13. The page says it plainly**: what will be sent, whose, what an assistant may change, that it goes to the company behind the assistant, and that it can't be taken back. When it comes to say that they may do more, agreements from before end.

## How a call travels

`/mcp` (names the assistant scheme explicitly, so a cookie never counts) → agreement checked, call recorded → tool → `ProsperaApiClient`, passing on the request's own bearer with a secret made at start-up
that only this process knows → the API, over loopback. The secret picks the assistant scheme for that request; without it the token meets the ordinary scheme, whose audience it doesn't have: 401. The
check is in the scheme and policy, so native gRPC paths meet it too. With `Auth:AssistantAudience` set, the server doesn't start unless `Api:BaseUrl` is loopback.

## Tools

| Tool | Answers |
|---|---|
| `get_overview` | today, the people's names, the budgets, what this assistant may see |
| `get_budget` | a budget's week so far: envelopes, spent, left, safe to spend and its working; or a month that is over: envelopes, budget and spent |
| `list_bills` | bills and income due between two dates, and whether paid |
| `list_goals` | each goal, how far along, when it should be reached |
| `list_accounts` | name, kind, owners, balance |
| `get_net_worth` | now, and by month |
| `get_spending` | money in and out by category, in whole months that are over |
| `get_forecast` | net worth, cash and debts by year, warnings, what was assumed, and for how many days old records are filled in |
| `list_what_ifs` | the saved what-ifs |
| `compare_what_ifs` | up to three saved ones against the forecast |
| `try_what_if` | changes given in the call against the forecast; saves nothing |
| `list_categories` | each category's id, name, group and kind, without archived ones |
| `add_category` | changes: a new category, as saved |
| `change_category` | changes: its name, its group or both, as saved |
| `add_rule` | changes, after the person's yes: the category it gives, and that it works on new payments only |

## Where the build is stricter

- An assistant's token must also be made out to the client id in the settings, carry the household's `member` role, and not be for the pages' audience as well.
- A saved what-if that changes pay, wage growth or taxed income is refused in `compare_what_ifs` too, and only its kinds of change are listed. Its result would give the pay away just as
  trying it would. Wage growth and new income marked as taxed can't be tried either.
- Tax settled, the difference in tax, and warnings with either in them are left out of every answer.
- **An assistant's forecast has no pay before tax and no tax.** `PlanBuilder`, where every forecast begins, asks who the request is from; nothing in a request can choose it. For
  an assistant each pay is plain income at the bill list's amount, nothing goes into super from pay, and no tax is settled or estimated, for the forecast, what-ifs and goals
  alike. A super account grows only by its rate. Leaving out fields wasn't enough: with growth at 0, a year's rise in super was 85% of the contributions, and varying one taxed amount showed
  the tax rate. So its super and net worth are lower or different from the pages', and each answer says so. Spending and bills can't show contributions either:
  a super account goes by recorded values, so it has no transactions or bills.
- **Past figures come only for whole months that are over.** With any dates allowed, a day at a time is a list of purchases. This month so far is left out, because asking today and
  tomorrow and subtracting gives a day. Past weeks are left out, because a month less its weeks can be a single day. A past month has no carried-over or left amounts, which are running totals.
- **Shares are only a worth.** No tool shows what is held, and no `ShareService` method is marked. A shares account counts in `list_accounts`, net worth, goals and the forecast as one figure.
  `list_accounts` gives no date for an account that goes by what it holds: that is the date of its oldest price, which is often the day of a trade. Two things still show: asking before and after a trade shows
  what moved, as for any account; and an account with one buy and no newer price is worth what was paid. In a forecast, shares grow and pay income by the rates typed for the account; no trade, dividend entry or franking credit is read, and nothing is taxed.
- A call that can't be recorded gets no answer, and neither does one that was still working when someone stopped it.
- Whoever signs in next as a person starts without that person's agreement.

## What still shows

The page says these too, except the last.

- **Pay before tax, roughly.** Take-home pay goes out, and tax tables are public. Recorded super balances show how super grew, and a tax refund or bill in the transactions counts in its category's total.
- **Some single payments.** A category with one purchase in a month shows it, and so does an envelope with one this week.
- **Single transactions, to one that asks every day.** None is given, but balances and this week's budget are as they are now, so what changed between two days is often one payment. That is the price of answering "can we afford this?"; the
  record of calls shows how often each tool was used each day.
- **Who hasn't agreed**, by name, and that a joint account was paid from somewhere that isn't seen.
- **One person can still take the other's place**, in several steps: unlink them, then either link a second account that has the household role to their record and agree as them, or make themselves an owner of their accounts. A household that
  really becomes one person needs the second way. The change record shows each step.

## Left for later
- **Worth and gain by holding**, as the shares design proposes (`list_holdings`). Gain together with worth gives the cost, which is one trade when there was only one, so it needs its own look.
- **Transactions**, as a second level each person chooses, after some real use. **Interest checks**, whose page explains them better.
- **Letting it suggest changes** beyond categories and rules, such as moving money between envelopes, which wait until a person accepts. Never direct writes.
- **Reaching it from outside the house.** Both addresses answer only at home, so hosted assistants can't connect. That needs its own decision once sign-in is real.

## Reviewed

The open questions and weaknesses of the first draft were ruled on before anything was built; the decisions above include the rulings.
