#!/usr/bin/env python3
"""Independent check of the worked example in docs/superpowers/specs/2026-12-26-budget-design.md.

Run: python3 docs/prospera/superpowers/plans/2026-12-26-budget-figures.py
Money is whole cents. Weeks start on Monday. It shares no code with Prospera.
"""
from datetime import date, timedelta

TODAY = date(2026, 12, 25)
START = date(2026, 11, 2)            # the budget's first Monday


def money(c):
    sign = "-" if c < 0 else ""
    c = abs(c)
    return f"{sign}${c // 100:,}.{c % 100:02d}"


def monday(d):
    return d - timedelta(days=d.weekday())


def share(weekly, d):
    """The part of a weekly amount that belongs to one day: the seven parts always total the weekly amount."""
    k = d.weekday()
    return weekly * (k + 1) // 7 - weekly * k // 7


def days(a, b):
    while a <= b:
        yield a
        a += timedelta(days=1)


def weekly_equivalent(amount, per_year):
    return -(-amount * per_year // 52)


BILLS = {"Electricity and gas": (520_00, 4), "Internet": (89_00, 12), "Home insurance": (2_150_00, 1)}
print("== Weekly amounts for smoothed bills ==")
for name, (amount, n) in BILLS.items():
    print(f"   {name:20} {money(amount):>10} x {n:>2} a year  ->  {money(weekly_equivalent(amount, n))} a week")
BILLS_WEEKLY = sum(weekly_equivalent(a, n) for a, n in BILLS.values())
print("   Bills envelope", money(BILLS_WEEKLY), "a week")

# envelope: weekly amount, opening balance, spending by date
ENV = {
    "Groceries": (280_00, 0, {}),
    "Eating out": (90_00, 0, {}),
    "Bills": (BILLS_WEEKLY, 1_480_00, {date(2026, 11, 12): 89_00, date(2026, 12, 3): 548_20, date(2026, 12, 12): 89_00}),
    "Holidays": (100_00, 0, {}),
}
# week start -> list of (day offset, cents)
GROCERIES = {
    date(2026, 11, 2): [(2, 141_20), (5, 124_20)], date(2026, 11, 9): [(1, 160_05), (5, 131_10)],
    date(2026, 11, 16): [(3, 248_90)], date(2026, 11, 23): [(2, 180_15), (6, 122_60)],
    date(2026, 11, 30): [(0, 62_10), (3, 119_40), (5, 89_80)], date(2026, 12, 7): [(2, 150_00), (5, 134_60)],
    date(2026, 12, 14): [(1, 128_45), (5, 140_00)], date(2026, 12, 21): [(0, 96_30), (2, 140_50)],
}
EATING = {
    date(2026, 11, 2): [(4, 72_50)], date(2026, 11, 9): [(3, 44_00), (5, 60_00)], date(2026, 11, 16): [(5, 88_40)],
    date(2026, 11, 23): [(4, 61_00)], date(2026, 11, 30): [(4, 96_30)], date(2026, 12, 7): [(3, 38_75), (5, 80_00)],
    date(2026, 12, 14): [(4, 83_20)], date(2026, 12, 21): [(1, 34_60), (3, 108_00)],
}
for name, table in (("Groceries", GROCERIES), ("Eating out", EATING)):
    for week, rows in table.items():
        for off, cents in rows:
            d = week + timedelta(days=off)
            ENV[name][2][d] = ENV[name][2].get(d, 0) + cents
# money moved between envelopes: (date, from, to, cents)
MOVES = [(date(2026, 12, 25), "Groceries", "Eating out", 50_00)]


def moved(name, a, b):
    return sum((c if to == name else -c if frm == name else 0) for d, frm, to, c in MOVES if a <= d <= b)


def spent(name, a, b):
    return sum(c for d, c in ENV[name][2].items() if a <= d <= b)


def balance(name, d):
    """Balance at the close of day d on the daily record."""
    weekly, opening, _ = ENV[name]
    return opening + sum(share(weekly, x) for x in days(START, d)) - spent(name, START, d) + moved(name, START, d)


print("\n== Daily parts of a weekly amount, Monday to Sunday ==")
for w in (280_00, 90_00, BILLS_WEEKLY):
    parts = [share(w, date(2026, 12, 21) + timedelta(days=k)) for k in range(7)]
    print("  ", money(w), "->", " ".join(money(p) for p in parts), "=", money(sum(parts)))

print("\n== Groceries and Eating out, week by week ==")
for name in ("Groceries", "Eating out"):
    w = START
    while w <= TODAY:
        end = min(w + timedelta(days=6), TODAY)
        carried = balance(name, w - timedelta(days=1)) if w > START else ENV[name][1]
        print(f"   {name:11} week of {w:%d %b}: carried in {money(carried):>9}  budget {money(ENV[name][0])}"
              f"  spent {money(spent(name, w, end)):>8}  moved {money(moved(name, w, end)):>7}"
              f"  left {money(carried + ENV[name][0] - spent(name, w, end) + moved(name, w, end)):>9}")
        w += timedelta(days=7)

WEEK = monday(TODAY)
SUNDAY = WEEK + timedelta(days=6)
M1, M2 = date(2026, 12, 1), date(2026, 12, 31)
print("\n== This week (21 to 27 Dec), as at 25 Dec ==")
tot = [0, 0, 0, 0, 0]
for name, (weekly, opening, _) in ENV.items():
    row = [balance(name, WEEK - timedelta(days=1)), weekly, spent(name, WEEK, TODAY), moved(name, WEEK, TODAY)]
    row.append(row[0] + row[1] - row[2] + row[3])
    tot = [a + b for a, b in zip(tot, row)]
    print(f"   {name:11} carried in {money(row[0]):>10}  budget {money(row[1]):>8}  spent {money(row[2]):>8}  moved {money(row[3]):>7}  left {money(row[4]):>10}")
print(f"   {'Total':11} carried in {money(tot[0]):>10}  budget {money(tot[1]):>8}  spent {money(tot[2]):>8}  moved {money(tot[3]):>7}  left {money(tot[4]):>10}")
week_left = {n: balance(n, WEEK - timedelta(days=1)) + ENV[n][0] - spent(n, WEEK, TODAY) + moved(n, WEEK, TODAY) for n in ENV}

print("\n== December (1 to 31 Dec), as at 25 Dec ==")
tot = [0, 0, 0, 0, 0]
for name, (weekly, opening, _) in ENV.items():
    budget = sum(share(weekly, d) for d in days(M1, M2))
    row = [balance(name, M1 - timedelta(days=1)), budget, spent(name, M1, TODAY), moved(name, M1, TODAY)]
    row.append(row[0] + row[1] - row[2] + row[3])
    tot = [a + b for a, b in zip(tot, row)]
    after = sum(share(weekly, d) for d in days(SUNDAY + timedelta(days=1), M2))
    assert row[4] - week_left[name] == after, name
    print(f"   {name:11} carried in {money(row[0]):>10}  budget {money(row[1]):>9}  spent {money(row[2]):>9}  moved {money(row[3]):>7}  left {money(row[4]):>10}"
          f"   = week's left {money(week_left[name])} + 28-31 Dec {money(after)}")
print(f"   {'Total':11} carried in {money(tot[0]):>10}  budget {money(tot[1]):>9}  spent {money(tot[2]):>9}  moved {money(tot[3]):>7}  left {money(tot[4]):>10}")
print("   December's budget for Eating out: 1-6 Dec", money(sum(share(90_00, d) for d in days(M1, date(2026, 12, 6)))),
      "+ three weeks", money(3 * 90_00), "+ 28-31 Dec", money(sum(share(90_00, d) for d in days(date(2026, 12, 28), M2))))
year = sum(share(90_00, d) for d in days(date(2026, 1, 1), date(2026, 12, 31)))
months = 0
for m in range(1, 13):
    last = (date(2026 + m // 12, m % 12 + 1, 1) - timedelta(days=1))
    months += sum(share(90_00, d) for d in days(date(2026, m, 1), last))
assert year == months
print("   Twelve months of 2026 for a $90.00 envelope total", money(months), "= the 365 daily parts", money(year))

print("\n== Is the Bills envelope keeping up? ==")
bal = week_left["Bills"]
print("   left at 25 Dec, this week's amount included", money(bal))
due = [(date(2027, 1, 12), "Internet", 89_00), (date(2027, 1, 14), "Home insurance", 2_150_00)]
worst = (0, None)
paid = 0
for d, name, amount in due:
    paid += amount
    weeks = sum(1 for x in days(TODAY + timedelta(days=1), d) if x.weekday() == 0)
    have = bal + weeks * BILLS_WEEKLY
    print(f"   by {d:%d %b} ({name}): will hold {money(have)} after {weeks} more weeks, needs {money(paid)}, short by {money(max(0, paid - have))}")

print("\n== Safe to spend, joint budget, at 25 Dec ==")
cash = 4_812_36 - 1_236_90
print("   cash: everyday", money(4_812_36), "card", money(-1_236_90), "=", money(cash))
NEXT_PAY = date(2026, 12, 31)
events = [(date(2026, 12, 28), "Health insurance", -368_00), (date(2026, 12, 31), "Aubrey's contribution", 2_300_00),
          (date(2027, 1, 1), "Home loan repayment", -3_236_00), (date(2027, 1, 12), "Internet", -89_00),
          (date(2027, 1, 14), "Home insurance", -2_150_00), (date(2027, 1, 14), "Aubrey's contribution", 2_300_00),
          (date(2027, 1, 15), "Sam's contribution", 4_200_00), (date(2027, 1, 28), "Health insurance", -368_00),
          (date(2027, 1, 28), "Aubrey's contribution", 2_300_00)]
living_weekly = [280_00, 90_00]
low = (None, None)
for d in days(TODAY, TODAY + timedelta(days=34)):
    flows = sum(c for e, _, c in events if e <= d)
    living = sum(share(w, x) for w in living_weekly for x in days(NEXT_PAY, d)) if d >= NEXT_PAY else 0
    p = cash + flows - living
    if d in (date(2026, 12, 28), date(2026, 12, 31), date(2027, 1, 1), date(2027, 1, 13), date(2027, 1, 14), date(2027, 1, 15), date(2027, 1, 28)):
        print(f"   {d:%a %d %b}: cash {money(cash)} + scheduled {money(flows)} - envelopes from 31 Dec {money(living)} = {money(p)}")
    if low[0] is None or p < low[0]:
        low = (p, d)
print("   lowest point", money(low[0]), "on", f"{low[1]:%a %d %b %Y}")
held = 0
window_due = {"Bills": 89_00 + 2_150_00, "Holidays": 0}
for name in ("Bills", "Holidays"):
    h = max(0, week_left[name] - window_due[name])
    print(f"   held in {name}: left {money(week_left[name])} less {money(window_due[name])} due in the window = {money(h)}")
    held += h
print("   safe to spend =", money(low[0]), "-", money(held), "=", money(low[0] - held))
spend_left = sum(max(0, week_left[n]) for n in ("Groceries", "Eating out"))
print("   left in spending envelopes this week", money(spend_left))

print("\n== Safe to spend, other cases ==")


def lowest(cash, events, reserved_from, envelopes, held):
    """envelopes: (weekly, [(due, amount)]). From reserved_from on, each takes the larger of its day parts and its bills."""
    best = None
    for d in days(TODAY, TODAY + timedelta(days=34)):
        living = 0
        for weekly, bills in envelopes:
            if d >= reserved_from:
                living += max(sum(share(weekly, x) for x in days(reserved_from, d)), sum(c for due, c in bills if reserved_from <= due <= d))
        p = cash + sum(c for e, _, c in events if e <= d) - living
        if best is None or p < best[0]:
            best = (p, d)
    return f"low {money(best[0])} on {best[1]:%d %b}, figure {money(best[0] - held)}"


others = [e for e in events if e[1] != "Internet"]
print("   Internet paid from Eating out:", lowest(cash, others, NEXT_PAY, [(280_00, []), (90_00, [(date(2027, 1, 12), 89_00)])], held))
print("   a $500.00 bill on 12 Jan paid from Eating out:", lowest(cash, others, NEXT_PAY, [(280_00, []), (90_00, [(date(2027, 1, 12), 500_00)])], held))
health = [e for e in events if e[1] == "Health insurance"]
print("   no pay, only Health insurance:", lowest(cash, health, TODAY + timedelta(days=1), [(280_00, []), (90_00, [])], held))
