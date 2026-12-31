namespace Mise.Server.Data;

public sealed class RecipeEntity
{
    public Guid Id { get; set; }
    public required string Title { get; set; }
    public string Description { get; set; } = "";
    public int Servings { get; set; }
    public int PrepMinutes { get; set; }
    public int CookMinutes { get; set; }
    public string SourceUrl { get; set; } = "";
    public string[] Tags { get; set; } = [];
    public Guid? RoastProfileId { get; set; }
    /// <summary>Good for batch cooking: planned over several days, it defaults to cooking once (the rest are leftovers).</summary>
    public bool Batchable { get; set; }
    /// <summary>The <c>Course</c> it usually is; 0 when nobody has said.</summary>
    public short Course { get; set; }
    /// <summary>The <c>SidesOffer</c>; 0 goes by the course.</summary>
    public short SidesOffer { get; set; }
    /// <summary>How many of <see cref="MakesUnit"/> it makes at its own servings; 0 when nobody has said.</summary>
    public decimal MakesQuantity { get; set; }
    public string MakesUnit { get; set; } = "";
    /// <summary>The <c>RecipeAmounts</c>; 0 goes by whether it says what it makes.</summary>
    public short Amounts { get; set; }
    /// <summary>The <c>Equipment</c> someone said it's mainly made with; 0 when nobody has.</summary>
    public short Equipment { get; set; }
    /// <summary>What <c>RecipeEquipment</c> works out, kept as plans don't load the steps. Null until it has been.</summary>
    public short? EquipmentFound { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<RecipeIngredientEntity> Ingredients { get; set; } = [];
    public List<RecipeStepEntity> Steps { get; set; } = [];
    /// <summary>What there is to know of its photos. The pictures are <see cref="RecipePhotoFileEntity"/>'s, which nothing here leads to.</summary>
    public List<RecipePhotoEntity> Photos { get; set; } = [];
}

public sealed class RecipeIngredientEntity
{
    public Guid RecipeId { get; set; }
    public int Position { get; set; }
    public decimal? Quantity { get; set; }
    public string Unit { get; set; } = "";
    public required string Name { get; set; }
    public string Note { get; set; } = "";
    public string OriginalText { get; set; } = "";
    /// <summary>The "pick from these" group the line belongs to ("" for a line always used).</summary>
    public string PickGroup { get; set; } = "";
    public bool PickedByDefault { get; set; }
    /// <summary>Only one of the group's lines is used ("chicken thighs or breast").</summary>
    public bool PickOne { get; set; }
    /// <summary>The same amount measured another way ("4 cups" of 500 g); null when the line gives only one.</summary>
    public decimal? SecondQuantity { get; set; }
    public string SecondUnit { get; set; } = "";
}

public sealed class RecipeStepEntity
{
    public Guid RecipeId { get; set; }
    public int Position { get; set; }
    public required string Text { get; set; }

    /// <summary>The timer rule, as <c>mise.recipes.v1.StepTimingKind</c>: 1 none, 2 fixed, 3 per kg, 4 roast guide, 5 a long wait.</summary>
    public short TimingKind { get; set; } = 1;

    /// <summary>Fixed: the step's minutes. Zero for other kinds.</summary>
    public int TimingMinutes { get; set; }

    /// <summary>Per kg: minutes per kilogram. Zero for other kinds.</summary>
    public decimal MinutesPerKg { get; set; }

    /// <summary>Per kg: minutes added to the per-kg time. Zero for other kinds.</summary>
    public int PlusMinutes { get; set; }

    /// <summary>Roast guide: the stage, as <c>mise.recipes.v1.RoastStage</c> (1 bench, 2 oven, 3 rest). Zero for other kinds.</summary>
    public short RoastStage { get; set; }

    /// <summary>A long wait: the minutes it's best left. Zero for other kinds, as are the next two.</summary>
    public int WaitMinutes { get; set; }

    public int WaitShortest { get; set; }

    public int WaitLongest { get; set; }

    /// <summary>Where it waits, as <c>mise.recipes.v1.WaitPlace</c>: 0 not said, 1 fridge, 2 bench, 3 freezer.</summary>
    public short WaitPlace { get; set; }

    /// <summary>What the steps before a long wait come to ("Make the dough"); empty when nobody has said.</summary>
    public string PartName { get; set; } = "";

    /// <summary>What the step cooks in, as <c>mise.recipes.v1.Appliance</c>: 0 none, 1 oven, 2 air fryer.</summary>
    public short Appliance { get; set; }

    /// <summary>The appliance's temperature for the step, °C; 0 means whatever it is already at (or no appliance).</summary>
    public int Celsius { get; set; }
}

/// <summary>A photo of the dish, or of a step (ADR-0015).</summary>
public sealed class RecipePhotoEntity
{
    public Guid Id { get; set; }
    public Guid RecipeId { get; set; }
    /// <summary>Its place among the recipe's photos. There can be gaps.</summary>
    public int Position { get; set; }
    /// <summary>The <see cref="RecipeStepEntity.Position"/> of the step it's of; null for one of the dish.</summary>
    public int? StepPosition { get; set; }
    public string Caption { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public int SmallWidth { get; set; }
    public int SmallHeight { get; set; }
    /// <summary>The large picture's.</summary>
    public int SizeBytes { get; set; }
    public DateTimeOffset AddedAt { get; set; }
}

/// <summary>A photo's two pictures, both JPEGs. By themselves, so that nothing that reads recipes can read them too.</summary>
public sealed class RecipePhotoFileEntity
{
    public Guid PhotoId { get; set; }
    public required byte[] Large { get; set; }
    public required byte[] Small { get; set; }
}
