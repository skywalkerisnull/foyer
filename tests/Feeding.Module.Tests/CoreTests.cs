namespace Feeding.Module.Tests;

public class CoreTests
{
    [Fact]
    public void Core_knows_nothing_of_the_ui()
    {
        var core = typeof(Feeding.Data.FeedingContext).Assembly;
        Assert.Equal("Feeding.Core", core.GetName().Name);
        Assert.DoesNotContain(core.GetReferencedAssemblies(), a => a.Name is "MudBlazor" or "Microsoft.JSInterop" or "Feeding" || a.Name!.StartsWith("Microsoft.AspNetCore.Components", StringComparison.Ordinal));
    }
}
