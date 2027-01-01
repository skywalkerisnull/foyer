using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.UnitTests;

/// <summary>What each part says it puts on the calendar.</summary>
public class CalendarShownTests
{
    /// <summary>A part that has dates without saying so couldn't be turned off.</summary>
    [Fact]
    public void Every_part_with_dates_has_a_switch()
    {
        IModule[] modules = [new Mise.Server.MiseModule(), new Potager.PotagerModule(), new Feeding.Module.FeedingModule(), new Prospera.Server.ProsperaModule(), new Tablinum.TablinumModule()];
        var with = modules.Where(m =>
        {
            var services = new ServiceCollection();
            m.AddServices(services, new ConfigurationBuilder().Build());
            return services.Any(s => s.ServiceType == typeof(IDates));
        }).Select(m => m.Info.Id);
        Assert.Equal(with.Order(), modules.Where(m => m.Info.Calendar is not null).Select(m => m.Info.Id).Order());
    }
}
