using Microsoft.EntityFrameworkCore;
using Potager.Data;

namespace Potager.UnitTests;

public class GardenPeopleTests
{
    /// <summary>All of these say who did something. One that's a record about somebody would have to stop them being removed.</summary>
    [Fact]
    public void Whatever_points_at_a_person_only_says_who_did_it()
    {
        using var db = new PotagerDbContext(new DbContextOptionsBuilder<PotagerDbContext>().UseNpgsql("Host=nowhere").Options);
        Assert.Equal([("fills", "filled_by"), ("harvests", "picked_by"), ("job_ticks", "done_by"), ("map_moves", "moved_by"), ("seed_packets", "added_by")], GardenPeople.Pointing(db));
    }
}
