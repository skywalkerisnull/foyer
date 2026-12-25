using Prospera.Contracts.V1;
using static Prospera.DemoData.AccountKey;

namespace Prospera.DemoData;

/// <summary>
/// Lives the household's eighteen months a day at a time. Dates that belong to the calendar (bills, tax refunds, December) follow
/// it; everything that happens once is so many months after the start, so any day can be today.
/// </summary>
internal sealed class HouseholdBuilder
{
    public const int DraftDays = 2;
    public const int DraftNewRows = 6;
    private const long PlumberCents = -285_00;
    private const long JointLow = 700_00;
    private const long TopUpStep = 500_00;
    // One of the first person's paydays, a Thursday; the others are a fortnight apart both ways.
    public static readonly DateOnly APayday = new(2026, 12, 17);

    private readonly SplitMix64 random;
    private readonly DateOnly start;
    private readonly DateOnly today;
    private readonly DateOnly payRise;
    private readonly DemoAccount[] accounts;
    // What the bank has, the draft's rows included.
    private readonly Dictionary<AccountKey, long> bank;
    private readonly InterestMeter homeInterest = new(), unitInterest = new(), carInterest = new(), savingsInterest = new();
    private readonly Dictionary<string, DateOnly> next = [];
    private readonly List<(DateOnly On, Action Post)> arriving = [];
    private readonly HashSet<DateOnly> mealDays = [];
    private readonly Dictionary<DateOnly, int> shops = [];

    private HouseholdBuilder(ulong seed, DateOnly today, string first, string second)
    {
        random = new SplitMix64(seed);
        this.today = today;
        start = StartFor(today);
        payRise = new DateOnly(today.Month >= 7 ? today.Year : today.Year - 1, 7, 1);
        accounts = Describe(first, second);
        bank = accounts.ToDictionary(a => a.Key, a => a.OpeningCents);
    }

    /// <summary>The first of the month eighteen months earlier.</summary>
    public static DateOnly StartFor(DateOnly today) => new DateOnly(today.Year, today.Month, 1).AddMonths(-18);

    public static Household Build(ulong seed, DateOnly today, string first, string second) => new HouseholdBuilder(seed, today, first, second).Run();

    private DateOnly On(int month, int day) => start.AddMonths(month).AddDays(day - 1);

    private DemoAccount[] Describe(string first, string second)
    {
        const int both = 5000, firstOnly = 10000, secondOnly = 0;
        var cut = On(9, 1);
        DemoAccount[] all =
        [
            new() { Key = Joint, Name = AccountNames.Joint, Institution = AccountNames.FirstBank, Kind = AccountKind.Transaction, LastFour = "4821", FirstShare = both, OpeningCents = 3_850_00 },
            new() { Key = First, Name = first + AccountNames.EverydayOf, Institution = AccountNames.FirstBank, Kind = AccountKind.Transaction, LastFour = "1178", FirstShare = firstOnly, OpeningCents = 2_140_00 },
            new() { Key = Second, Name = second + AccountNames.EverydayOf, Institution = AccountNames.SecondBank, Kind = AccountKind.Transaction, LastFour = "5530", FirstShare = secondOnly, OpeningCents = 1_620_00 },
            new() { Key = Rainy, Name = AccountNames.Rainy, Institution = AccountNames.FirstBank, Kind = AccountKind.Savings, FirstShare = both, OpeningCents = 9_200_00 },
            new() { Key = Card, Name = AccountNames.Card, Institution = AccountNames.FirstBank, Kind = AccountKind.CreditCard, LastFour = "9002", FirstShare = both, OpeningCents = -1_480_00 },
            new()
            {
                Key = HomeLoan, Name = AccountNames.HomeLoan, Institution = AccountNames.FirstBank, Kind = AccountKind.Mortgage, FirstShare = both, OpeningCents = -512_400_00,
                Terms = new([new(start, 609), new(cut, 584)], start.AddYears(27)),
            },
            new() { Key = Offset, Name = AccountNames.Offset, Institution = AccountNames.FirstBank, Kind = AccountKind.Offset, FirstShare = both, OpeningCents = 31_500_00 },
            new() { Key = Home, Name = "Home", Kind = AccountKind.Property, FirstShare = both },
            new() { Key = Unit, Name = "Unit, 4/18 Carrow Street", Kind = AccountKind.Property, FirstShare = both },
            new()
            {
                Key = UnitLoan, Name = AccountNames.UnitLoan, Institution = AccountNames.FirstBank, Kind = AccountKind.Mortgage, FirstShare = both, OpeningCents = -416_000_00,
                Terms = new([new(start, 640), new(cut, 615)], On(28 * 12 + 1, 1), On(37, 1)),
            },
            new() { Key = Car, Name = $"{second}'s car", Kind = AccountKind.Vehicle, FirstShare = secondOnly },
            new()
            {
                Key = CarLoan, Name = AccountNames.CarLoan, Institution = AccountNames.SecondBank, Kind = AccountKind.CarLoan, FirstShare = secondOnly, OpeningCents = -24_600_00,
                Terms = new([new(start, 749)], start.AddYears(4)),
            },
            new() { Key = FirstSuper, Name = $"{first}'s super", Institution = "Banksia Super", Kind = AccountKind.Super, FirstShare = firstOnly },
            new() { Key = SecondSuper, Name = $"{second}'s super", Institution = "Kestrel Super", Kind = AccountKind.Super, FirstShare = secondOnly },
            new() { Key = Funds, Name = AccountNames.Funds, Institution = "Tallow Street Invest", Kind = AccountKind.Shares, FirstShare = firstOnly },
            new() { Key = OldSaver, Name = "Old saver", Institution = AccountNames.SecondBank, Kind = AccountKind.Savings, FirstShare = secondOnly, OpeningCents = 842_16, ClosedOn = On(2, 12) },
        ];
        RecordValues(all);
        return all;
    }

    private void RecordValues(DemoAccount[] all)
    {
        void Value(AccountKey key, DateOnly date, long cents) => all[(int)key].Values[date] = cents;

        Value(Home, start, 905_000_00);
        Value(Home, On(8, 14), 930_000_00);
        Value(Home, Earlier(On(15, 1), today.AddDays(-95)), 948_000_00);
        Value(Unit, start, 520_000_00);
        Value(Unit, On(12, 15), 535_000_00);
        Value(Car, start, 31_000_00);
        Value(Car, On(13, 1), 27_500_00);

        var (one, two) = (148_300_00L, 96_750_00L);
        Value(FirstSuper, start, one);
        Value(SecondSuper, start, two);
        foreach (var quarterEnd in QuarterEnds(today))
        {
            one += one * random.Between(90, 240) / 10_000 + random.Between(2_960_00, 3_060_00);
            Value(FirstSuper, quarterEnd, one);
            two += two * random.Between(80, 230) / 10_000 + random.Between(2_300_00, 2_390_00);
            // Nobody has typed in the newest statement, so the value shows as old.
            if (quarterEnd < today.AddDays(-90)) Value(SecondSuper, quarterEnd, two);
        }

        var funds = 42_000_00L;
        Value(Funds, start, funds);
        for (var month = 2; month <= 14; month += 3)
        {
            funds += funds * random.Between(40, 260) / 10_000 + (month == 2 ? 1_000_00 : 1_500_00);
            Value(Funds, On(month, 20), funds);
        }
    }

    private IEnumerable<DateOnly> QuarterEnds(DateOnly until)
    {
        for (var month = start; ; month = month.AddMonths(1))
        {
            var end = month.AddMonths(1).AddDays(-1);
            if (end > until) yield break;
            if (end.Month % 3 == 0) yield return end;
        }
    }

    private Household Run()
    {
        for (var day = start; day <= today; day = day.AddDays(1))
        {
            Arrivals(day);
            MoneyIn(day);
            Transfers(day);
            Loans(day);
            JointBills(day);
            OnceOnly(day);
            if (IsAway(day)) AwaySpending(day);
            CardSpending(day);
            PersonalSpending(day);
            PlumberAndDraft(day);
            TopUpJoint(day);
            Close(day);
        }

        LeaveRecentTransfers();
        LeaveUncategorised();
        var draft = TakeDraft();
        return new Household { Start = start, Today = today, Accounts = accounts, Draft = draft, WrongStatement = RecordStatements() };
    }

    private Entry Post(AccountKey account, DateOnly day, long cents, string description, DemoCategory? category = null, AccountKey? transferTo = null, Route route = Route.Imported)
    {
        var entry = new Entry(account, day, cents, description, category, route) { TransferTo = transferTo };
        accounts[(int)account].Entries.Add(entry);
        // A bank never sees what was typed in by hand.
        if (route != Route.Manual) bank[account] += cents;
        return entry;
    }

    /// <summary>Moves money between two accounts, or not yet when it would arrive after today.</summary>
    private Entry? Move(AccountKey from, AccountKey to, DateOnly day, long cents, string outText, string inText, int daysToArrive = 0)
    {
        if (cents <= 0 || day.AddDays(daysToArrive) > today) return null;
        var paid = Post(from, day, -cents, outText);
        arriving.Add((day.AddDays(daysToArrive), () =>
        {
            var received = Post(to, day.AddDays(daysToArrive), cents, inText);
            (paid.OtherHalf, received.OtherHalf) = (received, paid);
        }));
        if (daysToArrive == 0) Arrivals(day);
        return paid;
    }

    /// <summary>The far sides of transfers that arrive today.</summary>
    private void Arrivals(DateOnly day)
    {
        foreach (var arrival in arriving.Where(a => a.On == day).ToList())
        {
            arriving.Remove(arrival);
            arrival.Post();
        }
    }

    private void MoneyIn(DateOnly day)
    {
        if (IsFirstPayday(day)) Post(First, day, day < payRise ? 3_380_20 : 3_450_77, "HALCYON SYSTEMS PAYROLL", Catalogue.Salary);
        if (day == SecondPayday(day)) Post(Second, day, day < payRise ? 5_905_40 : 6_003_34, "NORTHSHORE HEALTH SALARY", Catalogue.Salary);
        if (day == NextWeekday(new DateOnly(day.Year, day.Month, 3)))
        {
            // The unit stood empty for two weeks.
            var vacant = day.Month == On(7, 1).Month && day.Year == On(7, 1).Year;
            Post(Joint, day, vacant ? 1_119_90 : 2_239_81, "BRAY AND LOWE RENT 4/18 CARROW", Catalogue.RentReceived);
        }

        if (day is { Month: 8, Day: 19 }) Post(First, day, random.Between(1_680_00, 2_460_00), "TAX OFFICE REFUND", Catalogue.OtherIncome);
        if (day is { Month: 8, Day: 26 }) Post(Second, day, random.Between(1_180_00, 1_640_00), "TAX OFFICE REFUND", Catalogue.OtherIncome);
        if (day is { Month: 3 or 9, Day: 24 }) Post(First, day, random.Between(615_00, 668_00), "TALLOW STREET DISTRIBUTION", Catalogue.Dividends);
        if (day.AddDays(1).Day == 1) Post(Rainy, day, savingsInterest.Charge(), "CREDIT INTEREST", Catalogue.Interest);
    }

    private void Transfers(DateOnly day)
    {
        // The card first: it is cleared as it stood last night, before the day's shopping.
        if (day.Day == 14) Move(Joint, Card, day, -bank[Card], "REWARDS CARD PAYMENT 9002", "PAYMENT RECEIVED THANK YOU");
        if (IsFirstPayday(day)) Move(First, Joint, day, 2_300_00, "TRANSFER TO JOINT 4821", "TRANSFER FROM 1178");
        if (day == SecondPayday(day)) Move(Second, Joint, day, 4_200_00, "TRANSFER TO JOINT 4821", "TRANSFER FROM WATTLE MUTUAL 5530", daysToArrive: 1);
        if (day.Day == 20) Move(Joint, Rainy, day, 200_00, "TRANSFER TO RAINY DAY", "TRANSFER FROM JOINT 4821");
        if (day.Day == 22 && day >= On(1, 1)) Move(Joint, Offset, day, 1_000_00, "TRANSFER TO HOME OFFSET", "TRANSFER FROM JOINT 4821");
        if (day.Day == 6) Post(First, day, -500_00, "TALLOW STREET INVEST PURCHASE", transferTo: Funds);
        if (day == accounts[(int)OldSaver].ClosedOn) Move(OldSaver, Rainy, day, bank[OldSaver], "ACCOUNT CLOSED BALANCE OUT", "OLD SAVER CLOSING BALANCE");
        // Two of the same amount two days apart: Prospera can't tell which side goes with which.
        if (day == today.AddDays(-9) || day == today.AddDays(-7)) Move(Joint, Rainy, day, 200_00, "RAINY DAY EXTRA", "EXTRA FROM JOINT 4821")!.LeaveUnlinked = true;
    }

    private void Loans(DateOnly day)
    {
        if (day.Day == 1)
        {
            ChargeInterest(HomeLoan, homeInterest, day);
            // The opening balance already has the first day's repayment in it.
            if (day > start) Move(Joint, HomeLoan, day, 3_300_00, "HOME LOAN REPAYMENT", "REPAYMENT RECEIVED");
            var interest = ChargeInterest(UnitLoan, unitInterest, day);
            Move(Joint, UnitLoan, day, interest, "UNIT LOAN INTEREST PAYMENT", "INTEREST PAYMENT RECEIVED");
            ChargeInterest(CarLoan, carInterest, day);
        }

        if (day.Day == 15) Move(Second, CarLoan, day, 600_00, "CAR LOAN REPAYMENT", "REPAYMENT RECEIVED");
    }

    private long ChargeInterest(AccountKey loan, InterestMeter meter, DateOnly day)
    {
        var cents = meter.Charge();
        if (cents > 0) Post(loan, day, -cents, "INTEREST CHARGED", loan == UnitLoan ? Catalogue.UnitInterest : Catalogue.LoanInterest);
        return cents;
    }

    private void JointBills(DateOnly day)
    {
        void Bill(int onDay, long cents, string description, DemoCategory category)
        {
            if (day.Day == onDay) Post(Joint, day, -cents, description, category);
        }

        Bill(8, 89_00, "PINGLE BROADBAND", Catalogue.Phone);
        Bill(10, 16_99, "STREAMBOX", Catalogue.Subscriptions);
        Bill(12, 45_00, "PINGLE MOBILE", Catalogue.Phone);
        Bill(12, 45_00, "PINGLE MOBILE", Catalogue.Phone);
        Bill(25, 368_00, "KINDLY HEALTH COVER", Catalogue.HealthInsurance);
        Bill(27, 13_99, "TUNEFUL PREMIUM", Catalogue.Subscriptions);
        switch (day.Month % 3)
        {
            case 0:
                Bill(11, 210_00, "CLEARWELL WATER 4/18 CARROW", Catalogue.UnitCosts);
                Bill(18, 1_150_00, "CARROW STREET STRATA", Catalogue.UnitCosts);
                break;
            case 1:
                Bill(16, 520_00, "MARLOW COUNCIL RATES 4/18 CARROW", Catalogue.UnitCosts);
                // Dearest after winter's heating, then after summer's cooling.
                if (day.Day == 23) Bill(23, random.Between(0, 40_00) + (day.Month switch { 7 => 560_00, 10 => 600_00, 1 => 410_00, _ => 480_00 }), "BRIGHTWIRE ENERGY", Catalogue.Energy);
                break;
            default:
                Bill(24, 610_00, "MARLOW COUNCIL RATES", Catalogue.Rates);
                if (day.Day == 11) Bill(11, random.Between(240_00, 310_00), "CLEARWELL WATER", Catalogue.Water);
                break;
        }

        if (day.Month == 1) Bill(17, 2_150_00, "UMBRELLA TREE HOME INSURANCE", Catalogue.Insurance);
        if (day.Month == 3) Bill(28, 480_00, "LANDLORD COVER", Catalogue.UnitCosts);
        if (day.Month == 5) Bill(21, 1_380_00, "UMBRELLA TREE CAR INSURANCE", Catalogue.CarCosts);
        if (day.Month == 11) Bill(7, 890_00, "VEHICLE REGISTRATION", Catalogue.CarCosts);
    }

    private void OnceOnly(DateOnly day)
    {
        void Once(AccountKey account, int month, int onDay, long cents, string description, DemoCategory category)
        {
            if (day == On(month, onDay)) Post(account, day, -cents, description, category);
        }

        Once(Joint, 0, 18, 1_240_00, "SALTMARSH AIR", Catalogue.Holidays);
        Once(Joint, 3, 5, 1_890_00, "PELICAN POINT LODGE", Catalogue.Holidays);
        Once(Joint, 4, 16, 1_260_00, "RAPID HOT WATER 4/18 CARROW", Catalogue.UnitRepairs);
        Once(Card, 5, 21, 640_00, "MARLOW FAMILY DENTAL", Catalogue.Medical);
        Once(Card, 6, 24, 485_00, "TORQUE AND SONS SERVICE", Catalogue.CarCosts);
        Once(Joint, 8, 13, 1_960_00, "SALTMARSH AIR", Catalogue.Holidays);
        Once(Card, 8, 18, 310_00, "PAWS AND WHISKERS VET", Catalogue.OtherSpending);
        Once(Card, 9, 23, 1_699_00, "COLDSTREAM APPLIANCES", Catalogue.OtherSpending);
        Once(Joint, 10, 4, 1_640_00, "GANNET BAY CABINS", Catalogue.Holidays);
        Once(Card, 12, 9, 920_00, "ROUNDABOUT TYRES", Catalogue.CarCosts);
        Once(Second, 13, 13, 250_00, "WISHING WELL REGISTRY", Catalogue.Gifts);
        Once(First, 14, 8, 124_00, "MARLOW COUNCIL PARKING FINE", Catalogue.Fees);
        if (day is { Month: 12, Day: 3 or 7 or 11 or 15 or 18 or 21 }) Post(Card, day, -random.Between(45_00, 165_00), random.Pick(Catalogue.GiftShops), Catalogue.Gifts);
        if (day is { Month: 12, Day: 22 }) Post(Card, day, -random.Between(140_00, 210_00), "THE FESTIVE HAMPER CO", Catalogue.Gifts);
    }

    private bool IsAway(DateOnly day) => (day >= On(3, 12) && day <= On(3, 18)) || (day >= On(10, 10) && day <= On(10, 19));

    private void AwaySpending(DateOnly day)
    {
        for (var i = random.Between(1, 2); i > 0; i--) Post(Card, day, -Price(day, 18_50, 118_00), random.Pick(Catalogue.AwayMerchants), Catalogue.Holidays);
    }

    private void CardSpending(DateOnly day)
    {
        if (day == start || day.DayOfWeek == DayOfWeek.Saturday) PlanWeek(day);
        if (shops.TryGetValue(day, out var cents)) Post(Card, day, -cents, $"{random.Pick(Catalogue.Supermarkets)} {(IsAway(day) ? "SEASIDE" : "MARLOW")}", Catalogue.Groceries);
        if (IsDue("fuel", day, 8, 12)) Post(Card, day, -Price(day, 60_00, 95_00), random.Pick(Catalogue.FuelStops), Catalogue.Fuel);
        if (IsDue("travel card", day, 7, 13)) Post(Card, day, -40_00, "CITYHOP TRAVEL CARD TOP UP", Catalogue.PublicTransport);
        if (IsDue("chemist", day, 8, 18)) Post(Card, day, -Price(day, 11_00, 58_00), "WILLOW PHARMACY MARLOW", Catalogue.Medical);
        if (IsDue("hardware", day, 11, 25)) Post(Card, day, -Price(day, 14_00, 135_00), "HAMMER AND HINGE MARLOW", Catalogue.Repairs);
        if (!mealDays.Contains(day) || IsAway(day)) return;
        // A dear dinner at most every ten days or so.
        var kind = random.Between(1, 100);
        if (IsDue("dinner", day, 9, 16)) kind = 101;
        var (price, known, unknown) = kind switch
        {
            <= 52 => (Price(day, 4_80, 17_50), Catalogue.KnownCafes, Catalogue.UnknownCafes),
            <= 100 => (Price(day, 19_00, 46_00), Catalogue.KnownRestaurants, Catalogue.UnknownRestaurants),
            _ => (Price(day, 58_00, 140_00), Catalogue.KnownRestaurants, Catalogue.UnknownRestaurants),
        };
        Post(Card, day, -price, random.Pick(random.Chance(60) ? known : unknown), Catalogue.EatingOut);
    }

    /// <summary>
    /// A price, but never one the savings interest might also come to within days of it: Prospera would take the two for a transfer.
    /// </summary>
    private long Price(DateOnly day, int low, int high)
    {
        var cents = random.Between(low, high);
        var interest = (int)(bank[Rainy] * 460 / 120_000);
        var isNearMonthEnd = day.Day <= 4 || day.AddDays(4).Day <= 4;
        return isNearMonthEnd && Math.Abs(cents - interest) <= interest / 5 ? cents + interest / 2 : cents;
    }

    /// <summary>Shares a week's groceries over two or three shops, and picks the three to six days someone eats out.</summary>
    private void PlanWeek(DateOnly from)
    {
        var saturday = from.AddDays(-(((int)from.DayOfWeek + 1) % 7));
        var total = random.Between(274_00, 298_00);
        if (random.Chance(50))
        {
            shops[saturday] = total * random.Between(50, 56) / 100;
            shops[saturday.AddDays(4)] = total - shops[saturday];
        }
        else
        {
            shops[saturday] = total * random.Between(42, 47) / 100;
            shops[saturday.AddDays(3)] = total * random.Between(25, 29) / 100;
            shops[saturday.AddDays(5)] = total - shops[saturday] - shops[saturday.AddDays(3)];
        }

        var days = Enumerable.Range(0, 7).ToList();
        for (var i = random.Between(3, 6); i > 0; i--)
        {
            var chosen = random.Pick(days);
            days.Remove(chosen);
            mealDays.Add(saturday.AddDays(chosen));
        }
    }

    private void PersonalSpending(DateOnly day)
    {
        foreach (var who in new[] { First, Second })
        {
            var hobbies = who == First ? Catalogue.FirstHobbyShops : Catalogue.SecondHobbyShops;
            // A Monday each, in turn.
            if (day.DayOfWeek == DayOfWeek.Monday && day.DayNumber / 7 % 2 == (who == First ? 0 : 1)) Post(who, day, -34_95, "IRON LARK GYM", Catalogue.Fitness);
            if (IsDue($"clothes {who}", day, 14, 34)) Post(who, day, -Price(day, 32_00, 168_00), random.Pick(Catalogue.ClothesShops), Catalogue.Clothing);
            if (IsDue($"hobby {who}", day, 9, 22)) Post(who, day, -Price(day, 18_00, 96_00), random.Pick(hobbies), Catalogue.Hobbies);
            if (IsDue($"gift {who}", day, 35, 70)) Post(who, day, -Price(day, 35_00, 120_00), random.Pick(Catalogue.GiftShops), Catalogue.Gifts);
            if (IsDue($"cash {who}", day, 24, 48)) Post(who, day, -100_00, "CASH OUT MARLOW", Catalogue.OtherSpending);
            if (IsAway(day) || day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            if (random.Chance(66)) Post(who, day, -Price(day, 4_80, 6_80), random.Pick(Catalogue.KnownCafes), Catalogue.EatingOut);
            if (random.Chance(40)) Post(who, day, -Price(day, 9_50, 17_50), random.Pick(random.Chance(75) ? Catalogue.KnownRestaurants : Catalogue.UnknownCafes), Catalogue.EatingOut);
        }
    }

    /// <summary>Whether something that happens every so many days happens today; the first time is soon after the start.</summary>
    private bool IsDue(string what, DateOnly day, int fewest, int most)
    {
        if (!next.TryGetValue(what, out var due)) next[what] = due = start.AddDays(random.Between(1, most));
        if (day < due) return false;
        next[what] = day.AddDays(random.Between(fewest, most));
        return true;
    }

    private void PlumberAndDraft(DateOnly day)
    {
        if (day == today.AddDays(-4)) Post(Joint, day, PlumberCents, "Plumber, blocked drain", Catalogue.Repairs, route: Route.Manual);
        if (day < today.AddDays(-DraftDays)) return;

        if (day == today.AddDays(-DraftDays)) Post(Joint, day, PlumberCents, "TAP DOCTOR PLUMBING", route: Route.Draft);
        // Nobody has imported these days yet, except the sides of transfers.
        foreach (var entry in accounts[(int)Joint].Entries.Where(e => e.Date == day && !e.IsTransfer)) entry.Route = Route.Draft;
        if (day != today) return;
        var missing = DraftNewRows + 1 - accounts[(int)Joint].Entries.Count(e => e.Route == Route.Draft);
        for (var i = 0; i < missing; i++)
        {
            // A price band each, so no two rows can be taken for one another.
            Post(Joint, today.AddDays(-DraftDays + i * (DraftDays + 1) / missing), -(18_35 + i * 11_00 + random.Between(0, 8_00)), Catalogue.DraftMerchants[i], route: Route.Draft);
        }
    }

    /// <summary>Moves some more in when the joint account runs low, as people do before a big bill or after a holiday.</summary>
    private void TopUpJoint(DateOnly day)
    {
        if (bank[Joint] >= JointLow) return;
        var cents = (JointLow * 2 - bank[Joint] + TopUpStep - 1) / TopUpStep * TopUpStep;
        if (bank[First] - cents >= 600_00) Move(First, Joint, day, cents, "EXTRA TO JOINT 4821", "EXTRA FROM 1178");
        else Move(Rainy, Joint, day, cents, "RAINY DAY MONEY TO JOINT 4821", "RAINY DAY MONEY");
    }

    private void Close(DateOnly day)
    {
        long BalanceAtClose(AccountKey key) => bank[key];
        int Rate(AccountKey key) => accounts[(int)key].Terms!.RateOn(day);

        homeInterest.AccrueDay(-BalanceAtClose(HomeLoan) - Math.Max(0, BalanceAtClose(Offset)), Rate(HomeLoan));
        unitInterest.AccrueDay(-BalanceAtClose(UnitLoan), Rate(UnitLoan));
        carInterest.AccrueDay(-BalanceAtClose(CarLoan), Rate(CarLoan));
        savingsInterest.AccrueDay(BalanceAtClose(Rainy), 460);
    }

    private void LeaveRecentTransfers()
    {
        var joint = accounts[(int)Joint].Entries;
        foreach (var entry in joint.Where(e => e.Date > today.AddDays(-14) && e.OtherHalf is { Account: First or Second, Description: "TRANSFER TO JOINT 4821" })) entry.LeaveUnlinked = true;
        joint.Last(e => e.OtherHalf?.Account == Card).LeaveUnlinked = true;
        foreach (var entry in accounts.SelectMany(a => a.Entries).Where(e => e.LeaveUnlinked).ToList()) entry.OtherHalf!.LeaveUnlinked = true;
    }

    /// <summary>What no rule knows is still without a category when it is recent; older ones were done by hand.</summary>
    private void LeaveUncategorised()
    {
        foreach (var entry in accounts.SelectMany(a => a.Entries).Where(e => e.Route == Route.Imported && e.Date > today.AddDays(-42) && Catalogue.ByRule(e) is null)) entry.Category = null;
    }

    private DraftFile TakeDraft()
    {
        var joint = accounts[(int)Joint];
        // The bank's order: by date, and within a day as it happened.
        var ledger = joint.Entries.OrderBy(e => e.Date).ToList();
        joint.Entries.Clear();
        joint.Entries.AddRange(ledger);
        foreach (var other in accounts.Where(a => a.Key != Joint))
        {
            var sorted = other.Entries.OrderBy(e => e.Date).ToList();
            other.Entries.Clear();
            other.Entries.AddRange(sorted);
        }

        var seen = ledger.Where(e => e.Route == Route.Imported).TakeLast(3).ToHashSet();
        var rows = ledger.Where(e => e.Route == Route.Draft || seen.Contains(e)).ToList();
        return new DraftFile("joint-everyday-latest.csv", rows, rows.Single(e => e.Cents == PlumberCents), bank[Joint] - rows.Sum(e => e.Cents));
    }

    private (AccountKey, DateOnly) RecordStatements()
    {
        // Not one the plumber's visit could be on: the bank's date for it is still to come.
        var quarterEnds = QuarterEnds(today.AddDays(-5)).ToList();
        foreach (var account in accounts.Where(a => a.HasTransactions && a.ClosedOn is null))
        {
            foreach (var end in quarterEnds) account.Statements[end] = account.BalanceOn(end);
        }

        var wrong = quarterEnds[^2];
        accounts[(int)Second].Statements[wrong] += 20_00;
        return (Second, wrong);
    }

    private static bool IsFirstPayday(DateOnly day) => (day.DayNumber - APayday.DayNumber) % 14 == 0;

    /// <summary>The 15th of the day's month, or the Friday before when that is on a weekend.</summary>
    private static DateOnly SecondPayday(DateOnly day)
    {
        var payday = new DateOnly(day.Year, day.Month, 15);
        while (payday.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) payday = payday.AddDays(-1);
        return payday;
    }

    private static DateOnly NextWeekday(DateOnly day)
    {
        while (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) day = day.AddDays(1);
        return day;
    }

    private static DateOnly Earlier(DateOnly a, DateOnly b) => a < b ? a : b;
}
