#!/usr/bin/env python3
"""Independent check of the figures quoted in the forecast design and plan.

Run: python3 docs/prospera/superpowers/plans/2026-12-26-forecast-figures.py
It follows the rules in docs/superpowers/specs/2026-12-26-forecast-design.md and shares no code with
Prospera.Forecasting. Money is whole cents; rates are basis points (hundredths of a percent).
"""
from datetime import date, timedelta
from decimal import Decimal, ROUND_CEILING, getcontext

getcontext().prec = 40
UNITS = 10_000 * 365  # one cent of interest = 3,650,000 units of (cents x basis points x days)


def money(c):
    sign = "-" if c < 0 else ""
    c = abs(c)
    return f"{sign}${c // 100:,}.{c % 100:02d}"


def half_up(n, d):
    """Round n/d half away from zero, in integers."""
    q, r = divmod(abs(n), d)
    if 2 * r >= d:
        q += 1
    return q if n >= 0 else -q


def interest(units):
    return half_up(units, UNITS)


def annuity(owed, rate_bp, per_year, n):
    """Smallest level repayment that clears `owed` in n repayments, rounded up to a cent."""
    if rate_bp == 0:
        return -(-owed // n)
    r = Decimal(rate_bp) / Decimal(10_000 * per_year)
    exact = Decimal(owed) * r / (1 - (1 + r) ** (-n))
    return int(exact.quantize(Decimal(1), rounding=ROUND_CEILING))


def add_months(d, m, day):
    y, mo = divmod(d.year * 12 + d.month - 1 + m, 12)
    mo += 1
    last = (date(y + mo // 12, mo % 12 + 1, 1) - timedelta(days=1)).day
    return date(y, mo, min(day, last))


def run_loan(owed, rate_bp, start, months, repayment, offset=0, interest_only=False, rate_steps=(), one_offs=()):
    """Interest accrues at the close of every day on max(0, owed - offset); it is charged on the 1st, before
    that day's repayment. Returns (owed, [(date, interest, repayment, owed after)])."""
    rows, units, d = [], 0, start
    end = add_months(start, months, 1)
    steps, lumps = dict(rate_steps), dict(one_offs)
    while d <= end:
        rate_bp = steps.get(d, rate_bp)
        owed -= lumps.get(d, 0)          # a transfer in, before the day's loan step
        if d.day == 1 and d != start:
            charged = interest(units)
            units = 0
            owed += charged
            pay = charged if interest_only else min(repayment, owed)
            owed -= pay
            rows.append((d, charged, pay, owed))
        units += max(0, owed - offset) * rate_bp
        d += timedelta(days=1)
    return owed, rows


def resident_tax(income, brackets):
    """brackets: [(threshold dollars, rate in tenths of a percent)], ascending. Income in cents."""
    tax = 0
    for i, (floor, rate) in enumerate(brackets):
        ceiling = brackets[i + 1][0] * 100 if i + 1 < len(brackets) else None
        lo = floor * 100
        if income > lo:
            band = (min(income, ceiling) if ceiling else income) - lo
            tax += half_up(band * rate, 1000)
    return tax


FY2027 = [(0, 0), (18_200, 150), (45_000, 300), (135_000, 370), (190_000, 450)]


def lito(income):
    if income <= 37_500_00:
        return 700_00
    if income <= 45_000_00:
        return 700_00 - half_up((income - 37_500_00) * 5, 100)
    if income <= 66_667_00:
        return max(0, 325_00 - half_up((income - 45_000_00) * 15, 1000))
    return 0


def medicare(income, lower=28_011_00, upper=35_013_00):
    if income <= lower:
        return 0
    if income <= upper:
        return half_up((income - lower) * 10, 100)
    return half_up(income * 2, 100)


def tax_payable(income):
    return max(0, resident_tax(income, FY2027) - lito(income)) + medicare(income)


print("== Repayments (annuity, rounded up to a cent) ==")
print("A  $500,000 at 6.00%, 360 monthly      ", money(annuity(500_000_00, 600, 12, 360)))
print("B  $500,000 at 6.00%, 780 fortnightly  ", money(annuity(500_000_00, 600, 26, 780)))
print("C  $35,000 at 8.50%, 60 monthly        ", money(annuity(35_000_00, 850, 12, 60)))
print("D  $500,000 at 0%, 360 monthly         ", money(annuity(500_000_00, 0, 12, 360)))

print("\n== Daily interest ==")
print("E  $500,000 at 6.00% for 31 days       ", money(interest(500_000_00 * 600 * 31)))
print("F  the same with $40,000 in offset     ", money(interest(460_000_00 * 600 * 31)))
print("G  offset larger than the loan         ", money(interest(max(0, 500_000_00 - 600_000_00) * 600 * 31)))
print("H  $20,000 saved at 4.75% for 30 days  ", money(interest(20_000_00 * 475 * 30)))
print("I  $3,000 on a card at 20.99%, 30 days ", money(interest(3_000_00 * 2099 * 30)))

print("\n== J: principal and interest, $500,000 at 6.00%, from 1 Jan 2027, 12 months ==")
rep = annuity(500_000_00, 600, 12, 360)
owed, rows = run_loan(500_000_00, 600, date(2027, 1, 1), 12, rep)
for d, i, p, o in rows[:2] + rows[-1:]:
    print(f"   {d}  interest {money(i):>10}  repaid {money(p):>10}  owed {money(o)}")
print("   interest charged in 12 months", money(sum(r[1] for r in rows)), " owed on 1 Jan 2028", money(owed))

print("\n== K: the same with $40,000 held in offset throughout ==")
owed_k, rows_k = run_loan(500_000_00, 600, date(2027, 1, 1), 12, rep, offset=40_000_00)
print("   interest charged", money(sum(r[1] for r in rows_k)), " owed on 1 Jan 2028", money(owed_k),
      " interest saved", money(sum(r[1] for r in rows) - sum(r[1] for r in rows_k)))

print("\n== L: rate rises 0.50 points on 1 Jul 2027; minimum repayment is worked out again ==")
owed_l, rows_l = run_loan(500_000_00, 600, date(2027, 1, 1), 6, rep)
print("   owed after the 1 Jul 2027 repayment", money(owed_l))
print("   new minimum over the 354 repayments left at 6.50%", money(annuity(owed_l, 650, 12, 354)))

print("\n== M: interest only, $416,000 at 6.40%, from 1 Jan 2027 ==")
owed_m, rows_m = run_loan(416_000_00, 640, date(2027, 1, 1), 12, 0, interest_only=True)
for d, i, p, o in rows_m[:3]:
    print(f"   {d}  interest {money(i):>10}  repaid {money(p):>10}  owed {money(o)}")
print("   interest charged in 12 months", money(sum(r[1] for r in rows_m)), " owed", money(owed_m))
print("   interest-only ends 1 Jan 2028 with 300 monthly repayments left: repayment", money(annuity(416_000_00, 640, 12, 300)))

print("\n== N: final repayment. $1,000 at 6.00%, $400 a month from 1 Jan 2027 ==")
owed_n, rows_n = run_loan(1_000_00, 600, date(2027, 1, 1), 4, 400_00)
for d, i, p, o in rows_n:
    print(f"   {d}  interest {money(i):>7}  repaid {money(p):>8}  owed {money(o)}")

print("\n== Tax for 2026-27 (resident rates, low income offset, Medicare levy) ==")
for inc in (18_200, 30_000, 40_000, 45_000, 92_000, 118_000, 135_000, 200_000):
    c = inc * 100
    print(f"   {money(c):>12}: tax on income {money(resident_tax(c, FY2027)):>11}  offset {money(lito(c)):>8}"
          f"  Medicare {money(medicare(c)):>10}  payable {money(tax_payable(c)):>11}")

print("\n== Rental result and negative gearing, 2026-27 ==")
rent = 560_00 * 52
fees = half_up(rent * 77, 1000)
costs = 2_080_00 + 4_600_00 + 480_00 + 840_00 + 1_200_00   # rates, strata, insurance, water, repairs
interest_paid = sum(r[1] for r in rows_m)
works = 5_200_00
net = rent - fees - costs - interest_paid - works
print("   rent", money(rent), " agent fees", money(fees), " other costs", money(costs),
      " loan interest", money(interest_paid), " capital works", money(works))
# Shares follow OwnershipShares.Split: each rounded towards zero, the odd cent to the earlier-created owner.
second = int(net / 2)
first = net - second
print("   net rental result", money(net), " first owner", money(first), " second owner", money(second))
for salary, part in ((118_000_00, first), (92_000_00, second)):
    before, after = tax_payable(salary), tax_payable(salary + part)
    print(f"   salary {money(salary)}: payable {money(before)} without the rental, {money(after)} with it, less by {money(before - after)}")

print("\n== Super guarantee, 2026-27 ==")
for salary in (118_000_00, 92_000_00, 300_000_00):
    base = min(salary, 270_830_00)
    sg = half_up(base * 12, 100)
    ctax = half_up(sg * 15, 100)
    print(f"   salary {money(salary)}: guarantee {money(sg)}, contributions tax {money(ctax)}, added to super {money(sg - ctax)}")
per_pay = half_up(118_000_00, 26)
print("   $118,000 paid fortnightly:", money(per_pay), "a pay; guarantee", money(half_up(per_pay * 12, 100)),
      "; tax", money(half_up(half_up(per_pay * 12, 100) * 15, 100)))

print("\n== Estimated pay after tax when no payslip figure is known ==")
for salary, n in ((118_000_00, 26), (92_000_00, 12), (130_000_00, 26)):
    t = tax_payable(salary)
    gross, held = half_up(salary, n), half_up(t, n)
    print(f"   {money(salary)} over {n} pays: gross {money(gross)}, withheld {money(held)}, paid {money(gross - held)}")

print("\n== Growth: nominal yearly rate, added monthly, whole cents ==")
v = 948_000_00
for _ in range(12):
    v += half_up(v * 300, 120_000)
print("   $948,000 at 3.00% after 12 months", money(v))
v = 31_000_00
for _ in range(12):
    v += half_up(v * -1500, 120_000)
print("   $31,000 at -15.00% after 12 months", money(v))

print("\n== O: J with a set repayment of $3,500.00 ==")
owed_o, rows_o = run_loan(500_000_00, 600, date(2027, 1, 1), 12, 3_500_00)
print("   interest charged", money(sum(r[1] for r in rows_o)), " owed on 1 Jan 2028", money(owed_o))

print("\n== P: J with $20,000 paid into the loan on 1 Jul 2027 ==")
owed_p, rows_p = run_loan(500_000_00, 600, date(2027, 1, 1), 12, rep, one_offs=((date(2027, 7, 1), 20_000_00),))
print("   interest charged", money(sum(r[1] for r in rows_p)), " owed on 1 Jan 2028", money(owed_p))

print("\n== Q: savings, $20,000 at 0.50% base and 4.25% bonus when the balance grew; $500 in on the 15th ==")
bal, d, units_base, units_bonus, opened = 20_000_00, date(2027, 1, 1), 0, 0, 20_000_00
while d <= date(2027, 3, 31):
    if d.day == 15 and d.month != 3:
        bal += 500_00                      # no deposit in March, so no bonus that month
    units_base += bal * 50
    units_bonus += bal * 425
    nxt = d + timedelta(days=1)
    if nxt.day == 1:
        grew = bal > opened
        paid = interest(units_base + (units_bonus if grew else 0))
        bal += paid
        print(f"   {d}  grew {str(grew):5}  interest {money(paid):>8}  balance {money(bal)}")
        units_base = units_bonus = 0
        opened = bal
    d = nxt

print("\n== T: one everyday account through January 2027 ==")
def part(weekly, d):
    k = d.weekday()
    return weekly * (k + 1) // 7 - weekly * k // 7
bal, d = 5_000_00, date(2027, 1, 1)
while d <= date(2027, 1, 31):
    if d in (date(2027, 1, 7), date(2027, 1, 21)):
        bal += 3_450_77
    if d.day == 12:
        bal -= 89_00
    bal -= part(370_00, d)
    if d in (date(2027, 1, 6), date(2027, 1, 7), date(2027, 1, 12), date(2027, 1, 31)):
        print(f"   {d}  closes at {money(bal)}")
    d += timedelta(days=1)

print("\n== J at each month end of 2027 (for the month series) ==")
print("   owed at 31 Dec 2027", money(rows[-2][3]), " interest charged in calendar 2027", money(sum(r[1] for r in rows[:-1])))

FY2028 = [(0, 0), (18_200, 140), (45_000, 300), (135_000, 370), (190_000, 450)]


def standard_deduction(pay, claimed=0):
    """What s 25-130 of the ITAA 1997 adds from 2026-27: the lesser of $1,000 and assessable labour income, less the work
    deductions claimed, and not below zero. `pay` is after salary sacrifice."""
    return max(0, min(1_000_00, max(0, pay)) - claimed)


def working_offset(labour):
    """Working Australians tax offset, from 2027-28: nothing unless net labour income passes the tax-free threshold; then
    the lesser of $250 and the tax on that income alone (ITAA 1997 ss 61-155 and 61-160)."""
    return min(250_00, resident_tax(labour, FY2028)) if labour > 18_200_00 else 0


def withheld_2028(income):
    """The year's tax as pay is estimated from it: without the working offset, which is claimed in the return."""
    return max(0, resident_tax(income, FY2028) - lito(income)) + medicare(income)


def payable_2028(income, labour):
    """Both offsets come off the tax on income only, the working one first, and neither is refunded (s 63-10)."""
    left = max(0, resident_tax(income, FY2028) - working_offset(labour))
    return max(0, left - lito(income)) + medicare(income)


print("\n== U: one person, 2027-28, $118,000 paid fortnightly from 7 Jan 2027, no wage growth ==")
pays = [date(2027, 1, 7) + timedelta(days=14 * k) for k in range(60)]
in_year = [d for d in pays if date(2027, 7, 1) <= d <= date(2028, 6, 30)]
gross = half_up(118_000_00, 26)
pay_line = gross * len(in_year)
withheld = (gross - 3_450_77) * len(in_year)
standard = standard_deduction(pay_line)
due = payable_2028(pay_line - standard, pay_line - standard)
print(f"   {len(in_year)} pays, pay line {money(pay_line)}, standard deduction {money(standard)}, payable {money(due)}, withheld {money(withheld)}, settled {money(due - withheld)} on 31 Oct 2028")

print("\n== V: rental, 2027-28, run from 1 Jan 2027, no inflation ==")
_, rows_v = run_loan(416_000_00, 640, date(2027, 1, 1), 18, 0, interest_only=True)
interest_v = sum(r[1] for r in rows_v if date(2027, 7, 1) <= r[0] <= date(2028, 6, 30))
weeks = [date(2027, 1, 4) + timedelta(days=7 * k) for k in range(120)]
rent_v = 560_00 * sum(1 for d in weeks if date(2027, 7, 1) <= d <= date(2028, 6, 30))
fees_v = half_up(rent_v * 77, 1000)
net_v = rent_v - fees_v - costs - interest_v - works
second_v = int(net_v / 2)
first_v = net_v - second_v
print("   rent (weekly from Mon 4 Jan 2027)", money(rent_v), " fees at 7.7%", money(fees_v), " costs", money(costs),
      " interest charged 1 Jul 2027 to 1 Jun 2028", money(interest_v), " capital works", money(works))
print("   net", money(net_v), " first owner", money(first_v), " second owner", money(second_v))
for salary, part_ in ((118_000_00, first_v), (92_000_00, second_v)):
    labour = salary - standard_deduction(salary)
    alone, with_it = payable_2028(labour, labour), payable_2028(labour + part_, labour)
    print(f"   pay {money(salary)}: payable {money(alone)} alone, {money(with_it)} with the rental, less by {money(alone - with_it)}")

print("\n== W: $300,000 paid fortnightly: guarantee stops at the maximum contribution base ==")
g = half_up(300_000_00, 26)
counted, out = 0, []
for _ in range(26):
    base = min(g, 270_830_00 - counted)
    counted += base
    out.append(half_up(base * 12, 100))
print("   per pay", money(g), " contributions", [money(x) for x in out if x][0], "x", sum(1 for x in out if x == out[0]),
      "then", money([x for x in out if x and x != out[0]][0]), "then none; total", money(sum(out)))
print("   sacrifice $500 a fortnight + guarantee on $118,000:", money(26 * 500_00 + 26 * half_up(half_up(118_000_00, 26) * 12, 100)),
      "; at $800:", money(26 * 800_00 + 26 * half_up(half_up(118_000_00, 26) * 12, 100)))

print("\n== X: the working Australians tax offset, 2027-28 ==")
for what, pay, other in (
        ("pay $118,000                              ", 118_000_00, 0),
        ("no pay, $40,000 of interest               ", 0, 40_000_00),
        ("pay $19,200: the threshold, once deducted ", 19_200_00, 0),
        ("pay $20,000                               ", 20_000_00, 0),
        ("pay $20,000 and $11,000 of interest       ", 20_000_00, 11_000_00),
        ("pay $30,000 less $11,000 sacrificed       ", 19_000_00, 0),
        ("pay $21,000 and a rental loss of $1,500   ", 21_000_00, -1_500_00),
        ("pay $46,000                               ", 46_000_00, 0)):
    labour = pay - standard_deduction(pay)
    taxable = labour + other
    tax = resident_tax(taxable, FY2028)
    used = min(tax, working_offset(labour))
    low = min(tax - used, lito(taxable))
    print(f"   {what} taxable {money(taxable):>11}  tax on income {money(tax):>10}  working offset {money(working_offset(labour)):>7}, used {money(used):>7}"
          f"  low income offset used {money(low):>7}  payable {money(payable_2028(taxable, labour))}")

print("\n== Y: estimated pay after tax, 2027-28 ==")
t = withheld_2028(130_000_00)
print(f"   $130,000.00 over 26 pays: year's tax {money(t)}, gross {money(half_up(130_000_00, 26))}, withheld {money(half_up(t, 26))},"
      f" paid {money(half_up(130_000_00, 26) - half_up(t, 26))}")

print("\n== Z: the standard deduction for work-related expenses, 2026-27 ==")
for what, pay, claimed, other in (
        ("pay $118,000                              ", 118_000_00, 0, 0),
        ("pay $118,000, $400 claimed                ", 118_000_00, 400_00, 0),
        ("pay $118,000, $1,500 claimed              ", 118_000_00, 1_500_00, 0),
        ("no pay, $40,000 of interest               ", 0, 0, 40_000_00),
        ("pay $600 and $40,000 of interest          ", 600_00, 0, 40_000_00),
        ("pay $800 less $300 sacrificed, and the same", 500_00, 0, 40_000_00),
        ("pay $600, $700 claimed, and the same      ", 600_00, 700_00, 40_000_00),
        ("pay $118,000 and the first owner's loss   ", 118_000_00, 0, first),
        ("pay $92,000 and the second owner's loss   ", 92_000_00, 0, second)):
    added = standard_deduction(pay, claimed)
    taxable = max(0, pay - claimed - added + other)
    print(f"   {what} added {money(added):>9}  taxable {money(taxable):>11}  payable {money(tax_payable(taxable))}")


# What follows was added after the engine's review.

print("\n== AA: interest that accrued before the start ==")
# The opening balance, rate and offset stand for the days since the last charge; the charge itself then covers a whole period.
print("   loan $500,000 at 6.00%, charged on the 1st, start 15 Jan 2027: charged 1 Feb", money(interest(500_000_00 * 600 * (14 + 17))),
      " with $40,000 in offset", money(interest(460_000_00 * 600 * (14 + 17))))
print("   the same, start 1 Jan 2027 (the charge day: nothing waits)            ", money(interest(500_000_00 * 600 * 31)),
      " start 31 Jan 2027", money(interest(500_000_00 * 600 * (30 + 1))))
print("   card $3,000 at 20.99%, statement on the 20th, start 1 Dec 2027: 20 Dec", money(interest(3_000_00 * 2099 * (11 + 19))))
print("   savings $20,000 at 4.75%, start 20 Apr 2027: 30 Apr                   ", money(interest(20_000_00 * 475 * (19 + 11))),
      " start 30 Apr (the day it is paid: one day)", money(interest(20_000_00 * 475)))
before = (date(2026, 12, 1) - date(2026, 6, 1)).days          # charged on 1 Jul to 1 Dec 2026, each for the month before
print("   rental loan $416,000 at 6.40%, start 25 Dec 2026: charged from 1 Jul to the start, over", before, "days", money(interest(416_000_00 * 640 * before)),
      " then 1 Jan 2027, for December", money(interest(416_000_00 * 640 * (24 + 7))))
june = (date(2027, 7, 1) - date(2027, 6, 1)).days
print("   the same, start 1 Jul 2027: June's, charged that day", money(interest(416_000_00 * 640 * june)))

print("\n== BB: a set rate and general shifts ==")
# $500,000 (J). Set to 6.50% on 1 Jul; shifts of +0.75 from 1 Mar and +0.40 on 1 Jul do not move it. +0.25 from 1 Oct does.
def set_rate_loan(early):
    o, units, p, rate, out = 500_000_00, 0, rep, 600, {}
    d = date(2027, 1, 1)
    while d <= date(2027, 11, 1):
        new = 600 if d < date(2027, 3, 1) else 600 + early if d < date(2027, 7, 1) else 650 if d < date(2027, 10, 1) else 675
        if d.day == 1 and d != date(2027, 1, 1):
            o += interest(units); units = 0
            out[d] = min(p, o); o -= out[d]
        if new != rate:
            rate = new
            p = annuity(o, rate, 12, 361 - (d.year - 2027) * 12 - d.month)   # those left after today, to 1 Jan 2057
        units += o * rate
        d += timedelta(days=1)
    return o, out
for early in (0, 75):
    o, out = set_rate_loan(early)
    print(f"   +{early / 100:.2f} from 1 Mar: repaid 1 Aug {money(out[date(2027, 8, 1)])}, 1 Oct {money(out[date(2027, 10, 1)])},"
          f" 1 Nov {money(out[date(2027, 11, 1)])}, owed after it {money(o)}")

print("\n== CC: money in and out, March 2027 ==")
# Cash $10,000; a card owing $3,000 at 20.99% (statement 20th, start 1 Mar, so 9 days wait; $200 paid on the 14th); loan J's second repayment.
card = 3_000_00
card_interest = interest(3_000_00 * 2099 * (9 + 13) + (3_000_00 - 200_00) * 2099 * 1 + (3_000_00 - 200_00 + 500_00) * 2099 * 5)
flows_in = 6_000_00                                            # a pay
flows_out = 900_00 + 500_00 - 60_00 + card_interest + 299776 + 250_00   # a bill, card shopping on the 15th less a refund on the 25th, repayment, monthly into shares
one_off = 5_000_00 - 7_000_00                                  # drawn from a loan, and the deposit on a car
cash = 10_000_00 + 6_000_00 - 900_00 - 200_00 - 299776 - 250_00 + one_off
debt = card - 200_00 + 500_00 - 60_00 + card_interest
print("   card interest", money(card_interest), " money in", money(flows_in), " money out", money(flows_out), " one-off", money(one_off))
print("   change in cash", money(cash - 10_000_00), "= in - out + one-off + rise in card debt", money(flows_in - flows_out + one_off + debt - card))

print("\n== DD: tax without a pay, 2026-27: $1,000,000 saved at 4.75% from 1 Jul 2026 ==")
bal, total = 1_000_000_00, 0
for m in range(12):
    first = add_months(date(2026, 7, 1), m, 1)
    paid = interest(bal * 475 * (add_months(first, 1, 1) - first).days)
    bal += paid; total += paid
print("   interest", money(total), " tax to settle on 31 Oct 2027", money(tax_payable(total)))

print("\n== EE: interest only, $416,000 at 6.40%, charged on the 1st and repaid on the 15th, start between the two ==")
def between(offset):
    """What is owed at the start holds 1 January's charge, for December, which 15 January's repayment pays."""
    charge = interest((416_000_00 - offset) * 640 * 31)
    owed = 416_000_00 + charge
    before_repaid = (owed - offset) * 640 * 14                 # 1 to 14 January, from before the start or after it
    after = (416_000_00 - offset) * 640 * 17                   # 15 to 31 January
    return owed, charge, interest(before_repaid + after)
for offset in (0, 40_000_00):
    owed, first, second = between(offset)
    print(f"   offset {money(offset)}: owed at the start {money(owed)}, repaid 15 Jan {money(first)}, charged 1 Feb and repaid 15 Feb {money(second)}, owed then {money(416_000_00)}")
print("   start 20 Jan, after the repayment: owed", money(416_000_00), " charged 1 Feb and repaid 15 Feb", money(interest(416_000_00 * 640 * 31)))
year = interest(416_000_00 * 640 * (date(2027, 1, 1) - date(2026, 6, 1)).days)
print("   tax year 2026-27, start 10 Jan 2027: charged from 1 Jul to 1 Jan, on what was owed before the last charge", money(year))

print("\n== FF: the first tax year, 2026-27: $118,000 paid fortnightly from 2 Jul 2026, $3,450.77 after tax ==")
every = [date(2026, 7, 2) + timedelta(days=14 * k) for k in range(27)]
every = [d for d in every if d <= date(2027, 6, 30)]
for what, first in (("entered late, paid all year", date(2026, 7, 2)), ("a real start on 5 Nov", date(2026, 11, 5)), ("only from 31 Dec, as entered", date(2026, 12, 31))):
    n = sum(1 for d in every if d >= first)
    pay_line = half_up(118_000_00, 26) * n
    withheld = (half_up(118_000_00, 26) - 3_450_77) * n
    due = tax_payable(pay_line - standard_deduction(pay_line))
    print(f"   {what:<30} {n} pays, pay line {money(pay_line)}, withheld {money(withheld)}, payable {money(due)}, refund {money(withheld - due)}")

print("\n== GG: what repayments leave of an envelope of $1,000 a week ==")
def left(yearly, envelope=1_000_00):
    """The weekly equivalent rounds up to a cent, as budgets do."""
    return max(0, envelope - -(-yearly // 52))
for what, yearly in (("loan J, $2,997.76 a month", 299776 * 12), ("loan J repaid at $4,000.00 a month", 4_000_00 * 12), ("loan J repaid at $5,000.00 a month", 5_000_00 * 12),
                     ("loan M, interest only", 416_000_00 * 640 // 10_000), ("loan M after it, over 300 months", annuity(416_000_00, 640, 12, 300) * 12),
                     ("a card at $200.00 a month", 200_00 * 12), ("a card paid $3,000.00 in full", 3_000_00 * 12)):
    print(f"   {what:<36} {money(left(yearly))}")

print("\n== HH: an envelope of $1,000 a week that repays loan J, puts $300 into shares and $100 into savings, and spends the rest ==")
monday = left(299776 * 12)
print("   all of it but the repayment", money(monday), " shares", money(monday * 3 // 10), " savings", money(monday // 10), " spent", money(monday * 6 // 10))
print("   March 2027 (31 days: 4 weeks and Monday to Wednesday), $300 a week to shares:", money(4 * 300_00 + 300_00 * 3 // 7), " $100 to savings:", money(4 * 100_00 + 100_00 * 3 // 7))

print("\n== II: rent of $2,000 a month and $21,600 a year of interest that no terms charge, 2026-27 from 1 Jul 2026 ==")
print("   net rent", money(12 * 2_000_00 - 21_600_00), " with the loan cleared on 31 Dec 2026", money(24_000_00 - half_up(21_600_00 * 184, 365)))

print("\n== JJ: the demo household's envelopes that pay loans, 26 Dec 2026 to 31 Dec 2031, prices up 2.5% each 1 July ==")
def spent(envelope, repaid, only=False):
    """Only what the first repayment leaves rises. A higher one takes from it, a lower one frees money, and with nothing left to pay an envelope for loans only spends nothing."""
    total, d, spare, first = 0, date(2026, 12, 26), envelope - repaid(date(2026, 12, 26)), repaid(date(2026, 12, 26))
    while d <= date(2031, 12, 31):
        if (d.month, d.day) == (7, 1):
            spare += half_up(spare * 250, 10_000)
        now, i = repaid(d), d.weekday()
        week = 0 if only and now == 0 else max(0, spare - max(0, now - first))
        total += week * (i + 1) // 7 - week * i // 7
        d += timedelta(days=1)
    return total
weekly = lambda yearly: -(-yearly // 52)
home = spent(762_00, lambda d: weekly(3_300_00 * 12), True)
car = spent(139_00, lambda d: weekly(600_00 * 12) if d <= date(2029, 5, 15) else 0, True)       # its last repayment is on 15 May 2029, and frees the money from the day after
unit = spent(501_13, lambda d: weekly(half_up(416_000_00 * 615, 10_000)) if d <= date(2028, 7, 1) else weekly(2_718_57 * 12))    # $655.00 less its bills
print("   Home loan", money(home), " Car loan", money(car), " Unit", money(unit))
before = 1_857_192_99                                       # with 91f025e, whose three lines came to the sums below
print("   net worth on 31 Dec 2031", money(before + (126_91 + 145_23 + 4_422_46) - (home + car + unit)))
print("   the car loan's envelope frees", money(weekly(600_00 * 12) + 139_00 - weekly(600_00 * 12)), "a week in May 2029")
