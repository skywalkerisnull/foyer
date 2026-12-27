namespace Prospera.Server.Excel;

/// <summary>What a cell holds, which gives its format.</summary>
internal enum CellKind
{
    Blank,
    Text,
    Money,
    Date,
    Number,
    Rate,
    Exact,
    Units,
    Price,
}

/// <summary>One cell of a <see cref="Sheet"/>: a value, or a formula with the value it comes to.</summary>
internal readonly record struct Cell
{
    private Cell(CellKind kind, long value = 0, string? words = null, string? formula = null, long divisor = 1) =>
        (Kind, Value, Words, Expression, Divisor) = (kind, value, words, formula, divisor);

    public CellKind Kind { get; }

    /// <summary>Cents, a day number or a whole number. For a rate or an exact amount, what <see cref="Divisor"/> divides.</summary>
    internal long Value { get; }

    internal long Divisor { get; }

    internal string? Words { get; }

    /// <summary>The formula, without its equals sign; null for a plain value.</summary>
    internal string? Expression { get; }

    /// <summary>An empty cell.</summary>
    public static Cell Blank => default;

    /// <summary>Text, whatever it looks like: "=1+1" stays those four characters, never a formula.</summary>
    public static Cell Text(string? text) => string.IsNullOrEmpty(text) ? Blank : new(CellKind.Text, words: text);

    /// <summary>An amount in cents, shown as dollars; null is an empty cell.</summary>
    public static Cell Money(long? cents) => cents is { } known ? new(CellKind.Money, known) : Blank;

    /// <summary>A date; null is an empty cell.</summary>
    public static Cell Date(DateOnly? day) => day is { } known ? new(CellKind.Date, known.DayNumber) : Blank;

    /// <summary>A whole number.</summary>
    public static Cell Number(long value) => new(CellKind.Number, value);

    /// <summary>A rate or share in basis points: 584 shows as 5.84% and counts as 0.0584 in a formula.</summary>
    public static Cell Rate(long basisPoints) => Rate(basisPoints, 10_000);

    /// <summary>A rate as a fraction, for one that isn't a whole number of basis points: 1 and 8 show as 12.50%.</summary>
    public static Cell Rate(long numerator, long denominator) => new(CellKind.Rate, numerator, divisor: Positive(denominator));

    /// <summary>
    /// An amount in dollars as a fraction, for working that isn't rounded to a cent yet: 1 and 3 count as 0.333333333333333 and
    /// show as $0.3333.
    /// </summary>
    public static Cell Exact(long numerator, long denominator) => new(CellKind.Exact, numerator, divisor: Positive(denominator));

    /// <summary>Units of a share or a fund, in hundred-millionths: 12,050,000,000 is 120.5.</summary>
    public static Cell Units(long unitsE8) => new(CellKind.Units, unitsE8, divisor: 100_000_000);

    /// <summary>The price of one unit, in millionths of a dollar; null is an empty cell.</summary>
    public static Cell Price(long? micros) => micros is { } known ? new(CellKind.Price, known, divisor: 1_000_000) : Blank;

    /// <summary>
    /// A formula, with what it comes to. Apps that don't calculate, such as a phone's preview, show <paramref name="cached"/>, and
    /// its kind gives the cell its format. Excel works the formula out again when it opens the file.
    /// </summary>
    /// <param name="expression">In English with commas between arguments and no equals sign: <c>ROUND(B2*C2/12,2)</c>. Never put
    /// anything typed by a person or read from a file in it.</param>
    /// <param name="cached">The formula's value, worked out here.</param>
    public static Cell Formula(string expression, Cell cached)
    {
        if (expression.Length == 0 || expression[0] == '=') throw new ArgumentException("Give the formula without an equals sign.", nameof(expression));
        if (cached.Kind == CellKind.Blank || cached.Expression is not null) throw new ArgumentException("Give the value the formula comes to.", nameof(cached));
        return new(cached.Kind, cached.Value, cached.Words, expression, cached.Divisor);
    }

    private static long Positive(long denominator) => denominator > 0 ? denominator : throw new ArgumentOutOfRangeException(nameof(denominator));
}
