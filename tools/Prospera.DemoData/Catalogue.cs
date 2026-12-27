using Prospera.Contracts.V1;

namespace Prospera.DemoData;

/// <summary>Where the household shops and what for. Every name is invented.</summary>
internal static class Catalogue
{
    // The names a new Prospera starts with.
    public static readonly DemoCategory Salary = new("Income", "Salary", CategoryKind.Income);
    public static readonly DemoCategory Interest = new("Income", "Interest", CategoryKind.Income);
    public static readonly DemoCategory Dividends = new("Income", "Dividends", CategoryKind.Income);
    public static readonly DemoCategory OtherIncome = new("Income", "Other income", CategoryKind.Income);
    public static readonly DemoCategory Rates = new("Home", "Rates");
    public static readonly DemoCategory Insurance = new("Home", "Insurance");
    public static readonly DemoCategory Repairs = new("Home", "Repairs");
    public static readonly DemoCategory Energy = new("Utilities", "Electricity and gas");
    public static readonly DemoCategory Water = new("Utilities", "Water");
    public static readonly DemoCategory Phone = new("Utilities", "Internet and phone");
    public static readonly DemoCategory Groceries = new("Food", "Groceries");
    public static readonly DemoCategory EatingOut = new("Food", "Eating out");
    public static readonly DemoCategory Fuel = new("Transport", "Fuel");
    public static readonly DemoCategory PublicTransport = new("Transport", "Public transport");
    public static readonly DemoCategory CarCosts = new("Transport", "Registration and servicing");
    public static readonly DemoCategory Medical = new("Health", "Medical");
    public static readonly DemoCategory HealthInsurance = new("Health", "Health insurance");
    public static readonly DemoCategory Fitness = new("Health", "Fitness");
    public static readonly DemoCategory Clothing = new("Personal", "Clothing");
    public static readonly DemoCategory Hobbies = new("Personal", "Hobbies");
    public static readonly DemoCategory Gifts = new("Personal", "Gifts");
    public static readonly DemoCategory Subscriptions = new("Other", "Subscriptions");
    public static readonly DemoCategory Holidays = new("Other", "Holidays");
    public static readonly DemoCategory Fees = new("Other", "Fees");
    public static readonly DemoCategory LoanInterest = new("Other", "Loan interest");
    public static readonly DemoCategory OtherSpending = new("Other", "Other spending");

    // Added by the tool, so the unit's costs can be told from the home's.
    public static readonly DemoCategory RentReceived = new("Income", "Rent received", CategoryKind.Income);
    public static readonly DemoCategory UnitCosts = new("Investment property", "Unit running costs");
    public static readonly DemoCategory UnitRepairs = new("Investment property", "Unit repairs");
    public static readonly DemoCategory UnitInterest = new("Investment property", "Unit loan interest");

    public static readonly string[] Supermarkets = ["PADDOCK FRESH", "LARDER LANE", "CORNER BASKET"];
    public static readonly string[] FuelStops = ["REDGUM FUEL", "MILEPOST PETROL"];
    public static readonly string[] KnownCafes = ["BEAN ORDINARY", "THIRD CRUMPET"];
    public static readonly string[] KnownRestaurants = ["NOODLE FERRY", "SAFFRON SHED", "PIZZA PARLIAMENT"];
    public static readonly string[] UnknownCafes =
        ["LITTLE TERN CAFE", "SQ THE COPPER URN", "MILK AND MAGPIE", "HONEST TOASTIE BAR", "SQ PLUM STREET KIOSK", "THE TIN KETTLE"];
    public static readonly string[] UnknownRestaurants =
        ["LANTERN AND LIME", "OLD FERRY ROAD TAVERN", "DUMPLING WEATHER", "THE CROOKED OAR", "GRAPEVINE LOCAL", "SMOKE AND TIDE"];
    public static readonly string[] ClothesShops = ["THREAD AND BOBBIN CO", "NORTHERLY OUTFITTERS", "SOCK DRAWER MARLOW"];
    public static readonly string[] FirstHobbyShops = ["INKWELL BOOKS", "VINYL HARVEST", "THE PEDAL CLINIC"];
    public static readonly string[] SecondHobbyShops = ["CLAY DAY STUDIO", "TRELLIS NURSERY", "YARN HARBOUR"];
    public static readonly string[] GiftShops = ["PAPER LANTERN GIFTS", "MARMALADE AND MOSS", "THE TOY LOFT MARLOW"];
    public static readonly string[] AwayMerchants = ["PELICAN POINT GRILL", "SALT SHACK KIOSK", "DUNE BUGGY TOURS", "PELICAN POINT STORE", "REEF AND ROD HIRE"];
    /// <summary>For the draft's new rows, when too few bills fall in its days.</summary>
    public static readonly string[] DraftMerchants =
        ["MARLOW SWIM CENTRE", "FERNDALE MARKET STALL", "KEY AND HEEL BAR", "BRIGHT SPARK LAMPS", "MARLOW DRY CLEANERS", "THE JAM CUPBOARD"];

    /// <summary>In the order they are tried.</summary>
    public static readonly IReadOnlyList<DemoRule> Rules =
    [
        new("HALCYON SYSTEMS PAYROLL", Salary),
        new("NORTHSHORE HEALTH SALARY", Salary),
        new("BRAY AND LOWE RENT", RentReceived),
        new("CREDIT INTEREST", Interest),
        new("TALLOW STREET DISTRIBUTION", Dividends),
        new("TAX OFFICE REFUND", OtherIncome),
        new("INTEREST CHARGED", UnitInterest, AccountKey.UnitLoan),
        new("INTEREST CHARGED", LoanInterest),
        new("MARLOW COUNCIL RATES 4/18 CARROW", UnitCosts),
        new("CARROW STREET STRATA", UnitCosts),
        new("CLEARWELL WATER 4/18 CARROW", UnitCosts),
        new("LANDLORD COVER", UnitCosts),
        new("MARLOW COUNCIL RATES", Rates),
        new("CLEARWELL WATER", Water),
        new("BRIGHTWIRE ENERGY", Energy),
        new("PINGLE BROADBAND", Phone),
        new("PINGLE MOBILE", Phone),
        new("UMBRELLA TREE HOME INSURANCE", Insurance),
        new("UMBRELLA TREE CAR INSURANCE", CarCosts),
        new("VEHICLE REGISTRATION", CarCosts),
        new("KINDLY HEALTH COVER", HealthInsurance),
        new("STREAMBOX", Subscriptions),
        new("TUNEFUL PREMIUM", Subscriptions),
        .. Supermarkets.Select(m => new DemoRule(m, Groceries)),
        .. FuelStops.Select(m => new DemoRule(m, Fuel)),
        .. KnownCafes.Concat(KnownRestaurants).Select(m => new DemoRule(m, EatingOut)),
        new("CITYHOP TRAVEL CARD", PublicTransport),
        new("WILLOW PHARMACY", Medical),
        new("HAMMER AND HINGE", Repairs),
        new("IRON LARK GYM", Fitness),
    ];

    /// <summary>What the rules make of a description, as Prospera would: the first that matches.</summary>
    public static DemoCategory? ByRule(Entry entry) =>
        Rules.FirstOrDefault(r => (r.Account is null || r.Account == entry.Account) && entry.Description.Contains(r.Text, StringComparison.Ordinal))?.Category;

    /// <summary>What a shop sells, for those no rule knows.</summary>
    public static DemoCategory? ByShop(string description) =>
        ClothesShops.Contains(description) ? Clothing
        : FirstHobbyShops.Contains(description) || SecondHobbyShops.Contains(description) ? Hobbies
        : GiftShops.Contains(description) ? Gifts
        : description == "CASH OUT MARLOW" ? OtherSpending
        : Rules.FirstOrDefault(r => r.Account is null && description.Contains(r.Text, StringComparison.Ordinal))?.Category;
}
