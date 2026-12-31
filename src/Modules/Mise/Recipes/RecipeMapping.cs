using Google.Protobuf.WellKnownTypes;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Data;

namespace Mise.Server.Recipes;

internal static class RecipeMapping
{
    /// <param name="inches">Whether the home says pizza sizes in inches, for a dough whose steps say <c>{size}</c>.</param>
    public static Recipe ToContract(this RecipeEntity e, bool includeDetail = true, bool inches = false)
    {
        var r = new Recipe
        {
            Id = e.Id.ToString(),
            Title = e.Title,
            Description = e.Description,
            Servings = e.Servings,
            PrepMinutes = e.PrepMinutes,
            CookMinutes = e.CookMinutes,
            SourceUrl = e.SourceUrl,
            RoastProfileId = e.RoastProfileId?.ToString() ?? "",
            Batchable = e.Batchable,
            Course = (Course)e.Course,
            SidesOffer = (SidesOffer)e.SidesOffer,
            MakesQuantity = (double)e.MakesQuantity,
            MakesUnit = e.MakesUnit,
            Amounts = (RecipeAmounts)e.Amounts,
            ShownAmounts = Batches.Shown((RecipeAmounts)e.Amounts, e.MakesQuantity),
            Equipment = (Equipment)e.Equipment,
            ShownEquipment = RecipeEquipment.Shown(e),
            Bases = e.Bases,
            BaseMm = e.BaseMm,
            OffersSides = Sides.Offered((SidesOffer)e.SidesOffer, (Course)e.Course, e.Tags),
            CreateTime = Timestamp.FromDateTimeOffset(e.CreatedAt),
            UpdateTime = Timestamp.FromDateTimeOffset(e.UpdatedAt),
        };
        r.Tags.AddRange(e.Tags);
        r.Photos.AddRange(RecipePhotos.InOrder(e.Photos).Select(p => p.ToContract()));
        if (includeDetail)
        {
            r.Ingredients.AddRange(e.Ingredients.OrderBy(i => i.Position).Select(i =>
            {
                var c = new Ingredient { Unit = i.Unit, Name = i.Name, Note = i.Note, OriginalText = i.OriginalText, PickGroup = i.PickGroup, PickedByDefault = i.PickGroup.Length > 0 && i.PickedByDefault, PickOne = i.PickGroup.Length > 0 && i.PickOne, SecondUnit = i.SecondUnit };
                if (i.Quantity is { } q) c.Quantity = (double)q;
                if (i.SecondQuantity is { } second) c.SecondQuantity = (double)second;
                return c;
            }));
            foreach (var step in e.Steps.OrderBy(s => s.Position))
            {
                var shown = StepText.Show(step.Text, r.Ingredients, size: e.BaseMm > 0 ? Plans.PizzaSize.Text(e.BaseMm, inches) : null, count: e.Bases);
                r.Method.Add(new RecipeStep
                {
                    Text = step.Text, ShownText = shown, Timing = ToTiming(step), Appliance = (Appliance)step.Appliance, Celsius = step.Appliance == 0 ? 0 : step.Celsius,
                    PhotoIds = { r.Photos.Where(p => p.StepNumber == step.Position + 1).Select(p => p.Id) },
                });
                r.Steps.Add(shown);
            }
        }

        return r;
    }

    /// <summary>A stored step's timer, with the fields that don't belong to its kind zeroed.</summary>
    private static StepTiming ToTiming(RecipeStepEntity s)
    {
        var kind = (StepTimingKind)s.TimingKind;
        return kind switch
        {
            StepTimingKind.Fixed => new StepTiming { Kind = kind, Minutes = s.TimingMinutes },
            StepTimingKind.PerKg => new StepTiming { Kind = kind, MinutesPerKg = (double)s.MinutesPerKg, PlusMinutes = s.PlusMinutes },
            StepTimingKind.RoastGuide => new StepTiming { Kind = kind, RoastStage = (RoastStage)s.RoastStage },
            StepTimingKind.LongWait => new StepTiming
            {
                Kind = kind, WaitMinutes = s.WaitMinutes, ShortestMinutes = s.WaitShortest, LongestMinutes = s.WaitLongest, WaitPlace = (WaitPlace)s.WaitPlace, PartName = s.PartName,
            },
            _ => new StepTiming { Kind = StepTimingKind.None },
        };
    }

    /// <summary>
    /// A steps-only client's <c>steps</c> as written before: one it gives back as it read it (<c>shown_text</c>) is the stored step's own
    /// text again, amounts by name and all. Changes <paramref name="r"/>.
    /// </summary>
    public static void WithSteps(this Recipe r, Recipe stored)
    {
        if (r.Method.Count > 0) return;
        var at = 0;
        for (var i = 0; i < r.Steps.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(r.Steps[i])) continue;
            if (at < stored.Method.Count && r.Steps[i].Trim() == stored.Method[at].ShownText.Trim()) r.Steps[i] = stored.Method[at].Text;
            at++;
        }
    }

    /// <summary>
    /// Copies a validated contract recipe's content onto an entity, replacing lines wholesale. A non-empty
    /// <c>method</c> is used as given. Otherwise each <c>steps</c> string becomes a step, and keeps the timer of the
    /// <paramref name="previous"/> step at the same position with the same text (<see cref="WithSteps"/>), so a steps-only client doesn't wipe timers.
    /// </summary>
    public static void Apply(this RecipeEntity e, Recipe r, IReadOnlyList<RecipeStepEntity>? previous = null)
    {
        e.Title = r.Title.Trim();
        e.Description = r.Description.Trim();
        e.Servings = r.Servings;
        e.PrepMinutes = r.PrepMinutes;
        e.CookMinutes = r.CookMinutes;
        e.SourceUrl = r.SourceUrl.Trim();
        e.RoastProfileId = Guid.TryParse(r.RoastProfileId, out var roast) ? roast : null;
        e.Batchable = r.Batchable;
        e.Course = (short)r.Course;
        e.SidesOffer = (short)r.SidesOffer;
        e.Equipment = (short)r.Equipment;
        e.MakesQuantity = Math.Round((decimal)r.MakesQuantity, 2);
        e.MakesUnit = r.MakesUnit.Trim();
        e.Amounts = (short)r.Amounts;
        (e.Bases, e.BaseMm) = (r.Bases, r.BaseMm);
        e.Tags = r.Tags.Select(t => t.Trim().ToLowerInvariant()).Where(t => t.Length > 0).Distinct().ToArray();
        e.Ingredients = r.Ingredients.Select((i, n) => new RecipeIngredientEntity
        {
            RecipeId = e.Id,
            Position = n,
            Quantity = i.HasQuantity ? Math.Round((decimal)i.Quantity, 4) : null,
            Unit = i.Unit.Trim(),
            Name = i.Name.Trim(),
            Note = i.Note.Trim(),
            OriginalText = i.OriginalText.Trim(),
            PickGroup = i.PickGroup.Trim(),
            PickedByDefault = i.PickGroup.Trim().Length > 0 && i.PickedByDefault,
            PickOne = i.PickGroup.Trim().Length > 0 && i.PickOne,
            SecondQuantity = i.HasSecondQuantity ? Math.Round((decimal)i.SecondQuantity, 4) : null,
            SecondUnit = i.SecondUnit.Trim(),
        }).ToList();
        if (r.Method.Count > 0)
        {
            e.Steps = r.Method.Select(s => (Text: s.Text.Trim(), Step: s)).Where(s => s.Text.Length > 0)
                .Select((s, n) => WithHeat(WithTiming(new RecipeStepEntity { RecipeId = e.Id, Position = n, Text = s.Text }, s.Step.Timing), s.Step))
                .ToList();
        }
        else
        {
            var before = (previous ?? []).ToDictionary(s => s.Position);
            e.Steps = r.Steps.Select(s => s.Trim()).Where(s => s.Length > 0).Select((s, n) =>
            {
                var step = new RecipeStepEntity { RecipeId = e.Id, Position = n, Text = s };
                if (before.TryGetValue(n, out var old) && old.Text == s)
                {
                    step.TimingKind = old.TimingKind;
                    step.TimingMinutes = old.TimingMinutes;
                    step.MinutesPerKg = old.MinutesPerKg;
                    step.PlusMinutes = old.PlusMinutes;
                    step.RoastStage = old.RoastStage;
                    (step.WaitMinutes, step.WaitShortest, step.WaitLongest, step.WaitPlace, step.PartName) = (old.WaitMinutes, old.WaitShortest, old.WaitLongest, old.WaitPlace, old.PartName);
                    step.Appliance = old.Appliance;
                    step.Celsius = old.Celsius;
                }

                return step;
            }).ToList();
        }

        e.EquipmentFound = (short)RecipeEquipment.Find(e);
    }

    /// <summary>Stores a validated step's appliance and temperature; no appliance keeps no temperature.</summary>
    private static RecipeStepEntity WithHeat(RecipeStepEntity step, RecipeStep source)
    {
        step.Appliance = (short)source.Appliance;
        step.Celsius = source.Appliance == Appliance.Unspecified ? 0 : source.Celsius;
        return step;
    }

    /// <summary>Stores a validated timer on a step, keeping only the fields its kind uses.</summary>
    private static RecipeStepEntity WithTiming(RecipeStepEntity step, StepTiming? timing)
    {
        var t = timing ?? new StepTiming();
        switch (t.Kind)
        {
            case StepTimingKind.Fixed:
                step.TimingKind = (short)StepTimingKind.Fixed;
                step.TimingMinutes = t.Minutes;
                break;
            case StepTimingKind.PerKg:
                step.TimingKind = (short)StepTimingKind.PerKg;
                step.MinutesPerKg = Math.Round((decimal)t.MinutesPerKg, 2);
                step.PlusMinutes = t.PlusMinutes;
                break;
            case StepTimingKind.RoastGuide:
                step.TimingKind = (short)StepTimingKind.RoastGuide;
                step.RoastStage = (short)(t.RoastStage == RoastStage.Unspecified ? RoastStage.Oven : t.RoastStage);
                break;
            case StepTimingKind.LongWait:
                var wait = Cooking.LongWait.Of(t)!;
                step.TimingKind = (short)StepTimingKind.LongWait;
                (step.WaitMinutes, step.WaitShortest, step.WaitLongest, step.WaitPlace, step.PartName) = (wait.Minutes, wait.Shortest, wait.Longest, (short)t.WaitPlace, t.PartName.Trim());
                break;
            default:
                step.TimingKind = (short)StepTimingKind.None;
                break;
        }

        return step;
    }
}
