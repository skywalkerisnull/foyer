namespace Feeding.Models.Solids;

/// <summary>
/// Junction table for the self-referential parent-child hierarchy on SolidFood.
/// A food can have multiple parents (DAG, not strict tree).
/// </summary>
public class SolidFoodHierarchy
{
    public int ParentId { get; set; }
    public SolidFood Parent { get; set; } = null!;

    public int ChildId { get; set; }
    public SolidFood Child { get; set; } = null!;
}
