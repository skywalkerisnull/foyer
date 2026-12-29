using System.Text;
using Prospera.Server.Forecasts;
using Prospera.Server.Forecasts.Signals;

namespace Prospera.UnitTests.Signals;

/// <summary>Holds each way against the truth of the invented households. The numbers in the code were chosen on the first half of the seeds, and only the other half says how good they are.</summary>
public class MeasureSignals
{
    internal static readonly int[] Tuning = [.. Enumerable.Range(0, 50)], Aside = [.. Enumerable.Range(1_000, 50)];

    /// <summary>How far a week's estimate is from the truth, over a household's flows, in cents.</summary>
    internal static long Off(InventedHousehold household, Estimator way)
    {
        var records = new Records(household.Records, household.Latest);
        var groups = household.Flows.Where(f => f.Group is not null).GroupBy(f => f.Group!).ToDictionary(g => g.Key, g => new Whole(g));
        return household.Known.Sum(k => Math.Abs((way(k.Flow.Group is { } group ? Known.Now(k.Flow, groups[group], records) : Known.Now(k.Flow, records))?.For(1) ?? 0) - k.TruthWeekly));
    }

    [Fact]
    public void Print()
    {
        if (Environment.GetEnvironmentVariable("SIGNALS_REPORT") is not { Length: > 0 } path) return;
        var seeds = Environment.GetEnvironmentVariable("SIGNALS_ASIDE") == "1" ? Aside : Tuning;
        var ways = new Dictionary<string, Estimator>
        {
            ["plain"] = Estimators.Of(Step.PlainAverage, Caution.Usual, Estimators.AsItIs),
            ["recent"] = Estimators.Of(Step.Recent, Caution.Usual, Estimators.AsItIs),
            ["usual4"] = Estimators.Of(Step.UsualSizes, Caution.OnlyWhatIsPlain, Estimators.AsItIs),
            ["usual3"] = Estimators.Of(Step.UsualSizes, Caution.Usual, Estimators.AsItIs),
            ["usual2.5"] = Estimators.Of(Step.UsualSizes, Caution.More, Estimators.AsItIs),
            ["lvDesign"] = Lv(LevelRule.Designed),
            ["settled"] = Lv(LevelRule.Settled),
        };
        static double Mean(List<(InventedHousehold House, HouseholdSignals Signals)> some) =>
            some.Average(f => f.Signals.Flows.Zip(f.House.Known, (s, k) => Math.Abs(Prospera.Forecasting.Rates.Portion(s.Goes.Cents, 1, s.Over.Count) - k.TruthWeekly)).Sum()) / 100;
        static int Used(List<(InventedHousehold House, HouseholdSignals Signals)> some) => some.Count(f => f.Signals.Used == Step.Levels);
        Estimator Lv(LevelRule rule) => Estimators.Of(Step.Levels, Caution.Usual, Estimators.AsItIs, rule);
        var text = new StringBuilder("dollars a week from the truth, mean over seeds; hs = hindsight error in % of money moved\n");
        text.AppendLine($"{"",-28}" + string.Concat(ways.Keys.Select(k => $"{k,9}")) + $"{"chosen",9} | levels used | hs: plain recent usual levels");
        foreach (var (name, make) in InventedHouseholds.All)
        {
            var all = seeds.Select(make).ToList();
            var gated = all.ConvertAll(h => (House: h, Signals: SignalFinder.Find(h.Flows, h.Records, h.Latest)));
            text.Append($"{name,-28}" + string.Concat(ways.Values.Select(w => $"{all.Average(h => Off(h, w)) / 100,9:0.00}")) + $"{Mean(gated),9:0.00} | {Used(gated),11} | ");
            text.AppendLine($"{gated.Average(f => f.Signals.Plain.PartBp) / 100,6:0.0} {gated.Average(f => f.Signals.Steps[0].Without.PartBp) / 100,6:0.0} {gated.Average(f => f.Signals.Steps[0].With.PartBp) / 100,6:0.0} {gated.Average(f => f.Signals.Steps[1].With.PartBp) / 100,6:0.0}");
        }

        foreach (var (name, way) in ways)
        {
            var noise = seeds.Concat(seeds.Select(s => s + 50_000)).Select(InventedHouseholds.Noise).ToList();
            var said = noise.Select(h => { var r = new Records(h.Records, h.Latest); return h.Flows.Select(f => way(Known.Now(f, r))!).ToList(); }).ToList();
            text.AppendLine($"noise, {noise.Count} households, {name}: change in {said.Count(s => s.Any(e => e.ChangedOn is not null))}, unusual in {said.Count(s => s.Any(e => e.Unusual.Count > 0))}");
        }

        if (seeds == Tuning)
        {
            var noise = Enumerable.Range(100_000, 1_000).Select(InventedHouseholds.Noise).Select(h => (h.Flows, Records: new Records(h.Records, h.Latest))).ToList();
            foreach (var spreads in new[] { 6, 7, 8 })
            {
                foreach (var weeks in new[] { 9, 10, 12 })
                {
                    var way = Lv(LevelRule.Settled with { LeastSpreads = spreads, LeastWeeks = weeks });
                    var by = noise.SelectMany(n => n.Flows.Where(f => way(Known.Now(f, n.Records))!.ChangedOn is not null)).CountBy(f => f.Name);
                    var off = new[] { "new job", "old job ended", "rent rose", "groceries dearer" }.Select(n => $"{n} {Tuning.Average(s => Off(InventedHouseholds.All[n](s), way)) / 100:0.00}");
                    text.AppendLine($"{spreads} spreads, {weeks} weeks, 1,000 of noise: {string.Join(", ", by.Select(b => $"{b.Key} {b.Value}"))}; {string.Join(", ", off)}");
                }
            }
        }

        File.WriteAllText(path, text.ToString());
    }
}
