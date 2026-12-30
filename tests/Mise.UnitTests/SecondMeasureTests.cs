using Mise.Contracts.Recipes.V1;
using Mise.Server.Recipes;

namespace Mise.UnitTests;

/// <summary>"500 g flour (4 cups)" is one amount measured two ways; anything less sure stays in the note.</summary>
public class SecondMeasureTests
{
    [Theory]
    [InlineData("1.5 g dry yeast (1/2 tsp)", 1.5, "g", 0.5, "tsp", "dry yeast", "")]
    [InlineData("500 g self-raising flour (4 cups)", 500, "g", 4, "cup", "self-raising flour", "")]
    [InlineData("500 g (4 cups) flour, sifted", 500, "g", 4, "cup", "flour", "sifted")]
    [InlineData("450g flour (approx. 3 3/4 cups)", 450, "g", 3.75, "cup", "flour", "")]
    [InlineData("60 g cheese (about ½ cup), grated", 60, "g", 0.5, "cup", "cheese", "grated")]
    [InlineData("1 cup (250ml) milk", 1, "cup", 250, "ml", "milk", "")]
    [InlineData("1 cup brown sugar (200 g, packed)", 1, "cup", 200, "g", "brown sugar", "packed")]
    [InlineData("1 cup brown sugar (200 g firmly packed)", 1, "cup", 200, "g", "brown sugar", "firmly packed")]
    [InlineData("500 g flour (4 cups; plus extra for dusting)", 500, "g", 4, "cup", "flour", "plus extra for dusting")]
    [InlineData("250 g butter (softened) (1 cup)", 250, "g", 1, "cup", "butter", "softened")]
    [InlineData("1 small onion (about ½ cup)", 1, "", 0.5, "cup", "small onion", "")]
    [InlineData("2 cans tomatoes (800 g total)", 2, "can", 800, "g", "tomatoes", "")]
    [InlineData("7 g yeast (1 packet)", 7, "g", 1, "packet", "yeast", "")]
    public void Reads_the_same_amount_measured_another_way(string line, double quantity, string unit, double second, string secondUnit, string name, string note)
    {
        var i = IngredientParser.Parse(line);

        Assert.Equal((quantity, unit), (i.Quantity, i.Unit));
        Assert.True(i.HasSecondQuantity);
        Assert.Equal((second, secondUnit), (i.SecondQuantity, i.SecondUnit));
        Assert.Equal((name, note, line), (i.Name, i.Note, i.OriginalText));
    }

    [Theory]
    [InlineData("500 g sugar (125g for each 500g of fruit)", "125g for each 500g of fruit")]
    [InlineData("2 small eggplants (approx. 300g each)", "approx. 300g each")]
    [InlineData("2 small eggplants (300g)", "300g")]
    [InlineData("680 g tomatoes (2 x 340ml cans)", "2 x 340ml cans")]
    [InlineData("1 can tomatoes (400 g)", "400 g")]
    [InlineData("1 packet yeast (7 g)", "7 g")]
    [InlineData("1 (400 g) can tomatoes", "400 g")]
    [InlineData("1 cup rice (3 cups cooked)", "3 cups cooked")]
    [InlineData("400 g chickpeas (240 g drained)", "240 g drained")]
    [InlineData("400 g chickpeas (240 g, drained)", "240 g, drained")]
    [InlineData("500 g flour (3-4 cups)", "3-4 cups")]
    [InlineData("1-2 cups milk (250 ml)", "1–2; 250 ml")]
    [InlineData("1 cup plus 2 tbsp flour (160 g)", "160 g")]
    [InlineData("1 kg potatoes (600 g)", "600 g")]
    [InlineData("1 tbsp dill (or 1 tsp dried)", "or 1 tsp dried")]
    [InlineData("20 g ginger (2 cm)", "2 cm")]
    [InlineData("salt (1 tsp)", "1 tsp")]
    public void Leaves_it_in_the_note_when_unsure(string line, string note)
    {
        var i = IngredientParser.Parse(line);

        Assert.False(i.HasSecondQuantity);
        Assert.Equal("", i.SecondUnit);
        Assert.Equal(note, i.Note);
    }

    [Fact]
    public void How_something_is_made_is_no_second_measure() =>
        Assert.False(IngredientParser.Parse("375 ml coconut milk (made from 1 cup (250ml) coconut cream + 2.5 cups water)").HasSecondQuantity);

    [Theory]
    [InlineData("1.5 g dry yeast (1/2 tsp)")]
    [InlineData("500 g flour (approx. 4 cups, sifted), plus extra")]
    public void Editing_and_saving_unchanged_reads_the_same(string line)
    {
        var read = IngredientParser.Parse(line);

        Assert.Equal(line, IngredientParser.ToText([read]));
        Assert.Equal(read, IngredientParser.Parse(IngredientParser.ToText([read])));
    }

    [Theory]
    [InlineData(500, "g", 4, "cup", "500 g flour (4 cups), sifted")]
    [InlineData(12.5, "g", 1, "tbsp", "12.5 g flour (1 tbsp), sifted")]
    [InlineData(1.5, "cup", 187.25, "g", "1½ cups flour (187.25 g), sifted")]
    public void A_line_with_nothing_written_is_rebuilt_to_read_the_same(double quantity, string unit, double second, string secondUnit, string line)
    {
        var i = new Ingredient { Quantity = quantity, Unit = unit, SecondQuantity = second, SecondUnit = secondUnit, Name = "flour", Note = "sifted" };

        Assert.Equal(line, IngredientParser.LineOf(i));
        i.OriginalText = line;
        Assert.Equal(i, IngredientParser.Parse(line));
    }

    [Fact]
    public void Reading_again_lists_what_would_change_and_nothing_else()
    {
        var (changes, lines) = ReadAgain.Look(["500 g flour (4 cups)", "", "2 eggs", "Cake\t500 g flour (4 cups)\t500.0000\tg\tflour\t4 cups", "Cake\t2 eggs\t2.0000\t\teggs\t", "Cake\tsalt\t\\N\t\tsalt\t"]);

        Assert.Equal(5, lines);
        Assert.Equal([("", "500 g | flour | note: 4 cups", "500 g · 4 cup | flour"), ("Cake", "500 g | flour | note: 4 cups", "500 g · 4 cup | flour")],
            changes.Select(c => (c.Recipe, c.Was, c.Now)));
        Assert.Throws<FormatException>(() => ReadAgain.Look(["a\tb"]));
    }
}

/// <summary>Amounts as they're said.</summary>
public class AmountTextTests
{
    [Theory]
    [InlineData(4, "cup", "4 cups")]
    [InlineData(1.5, "cup", "1½ cups")]
    [InlineData(1, "cup", "1 cup")]
    [InlineData(0.5, "cup", "½ cup")]
    [InlineData(0.999, "cup", "1 cup")]
    [InlineData(1.01, "cup", "1 cup")]
    [InlineData(2, "clove", "2 cloves")]
    [InlineData(3, "slice", "3 slices")]
    [InlineData(2, "sachet", "2 sachets")]
    [InlineData(2, "bunch", "2 bunches")]
    [InlineData(1, "cups", "1 cup")]
    [InlineData(2, "tsp", "2 tsp")]
    [InlineData(2, "lb", "2 lb")]
    [InlineData(5, "cm", "5 cm")]
    [InlineData(3, "", "3")]
    [InlineData(1000, "g", "1 kg")]
    [InlineData(1250, "g", "1.25 kg")]
    [InlineData(1500, "ml", "1.5 L")]
    public void Units_read_naturally(double quantity, string unit, string said) => Assert.Equal(said, AmountText.Of(quantity, unit));

    [Theory]
    [InlineData(0.0625, "0.06")]
    [InlineData(0.0156, "0.02")]
    [InlineData(0.004, "0.004")]
    [InlineData(0.0001, "0.0001")]
    [InlineData(0.00001, "0.0001")]
    public void A_very_little_is_never_nothing(double quantity, string said) => Assert.Equal(said, QuantityFormatter.Format(quantity));

    [Fact]
    public void No_amount_however_small_or_scaled_reads_as_nothing()
    {
        foreach (var quantity in new[] { 0.0001, 0.005, 0.0099, 0.01, 0.0199, 0.02, 0.0625, 0.125, 0.98, 1 })
        foreach (var scale in new[] { 0.01, 0.125, 0.25, 1, 3 })
        {
            var line = AmountText.Scaled(new Ingredient { Quantity = 1, Unit = "g", SecondQuantity = quantity, SecondUnit = "tsp", Name = "yeast" }, scale);
            Assert.True(line.SecondQuantity > 0);
            Assert.DoesNotMatch("^(0(\\.0*)?)? ", AmountText.Second(line));
        }
    }

    [Fact]
    public void Both_measures_grow_together()
    {
        var line = AmountText.Scaled(IngredientParser.Parse("1.5 g dry yeast (½ tsp)"), 2);

        Assert.Equal("3 g · 1 tsp", AmountText.Both(line));
        Assert.Equal("3 g (1 tsp)", AmountText.InWords(line));
        Assert.Equal("×2 of 1½ g · ½ tsp", Mise.Server.Web.CookText.ScaledFrom(line, 2));
    }
}
