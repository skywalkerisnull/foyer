using Microsoft.EntityFrameworkCore;
using Potager.Data;

namespace Potager.UnitTests;

public class GardenPeopleTests
{
    /// <summary>All of these say who did something, was told or is waiting. One that's a record about somebody would have to stop them being removed.</summary>
    [Fact]
    public void Whatever_points_at_a_person_only_says_who_did_it()
    {
        using var db = new PotagerDbContext(new DbContextOptionsBuilder<PotagerDbContext>().UseNpgsql("Host=nowhere").Options);
        Assert.Equal(["chore_records.person_id", "chore_records.recorded_by", "chores.person_id", "fill_notices.person_id", "fills.filled_by", "frost_nights.person_id", "harvests.picked_by", "job_ticks.done_by", "map_moves.moved_by", "seed_packets.added_by", "sow_notices.person_id", "spray_waits.person_id", "sprays.sprayed_by"],
            GardenPeople.Naming(db).Select(c => c.ToString()));
    }
}
