using System.Text.RegularExpressions;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.DataProtection;

namespace Foyer.UnitTests;

/// <summary>What parts are asked about people, how a part knows it's Foyer asking, and what their answers stop (ADR-0014).</summary>
public partial class AboutPeopleTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Clock clock = new();
    private static readonly IDataProtectionProvider Keys = new EphemeralDataProtectionProvider();
    private FrontProof Proof(IDataProtectionProvider? keys = null) => new(keys ?? Keys, used, clock);
    private readonly UsedHere used = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_proof_is_for_one_question_at_one_address_once()
    {
        using var home = CurrentHome.Be(Guid.NewGuid());
        var (front, part) = (Proof(), Proof());
        var made = front.Make("/_about-people/alpha", [1, 2]);
        Assert.True(part.IsOne(made));
        Assert.False(await part.TakeAsync(made, "/_about-people/beta", [1, 2], Ct));
        Assert.False(await part.TakeAsync(made, "/_about-people/alpha", [1, 3], Ct));
        Assert.True(await part.TakeAsync(made, "/_about-people/alpha", [1, 2], Ct));
        Assert.False(await part.TakeAsync(made, "/_about-people/alpha", [1, 2], Ct));
    }

    [Fact]
    public async Task A_proof_lasts_half_a_minute_and_only_our_keys_make_one()
    {
        using var home = CurrentHome.Be(Guid.NewGuid());
        var made = Proof().Make("/a", [1]);
        Assert.False(Proof(new EphemeralDataProtectionProvider()).IsOne(made));
        Assert.False(Proof().IsOne("anything"));
        Assert.False(Proof().IsOne(null));
        clock.Now += TimeSpan.FromSeconds(31);
        Assert.False(await Proof().TakeAsync(made, "/a", [1], Ct));
    }

    private static PartSaid<Yes> Said(string name, bool? answer) =>
        new(new(name.ToLowerInvariant(), name, "", "home", "#fff", [], []), answer is { } a ? new Yes(a) : null);

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "Beta has something of Sam's. Take them out of it there first.")]
    [InlineData(null, "Beta can't be reached, so there's no telling what it has. Try again in a moment.")]
    public void Someone_is_removed_only_when_every_part_says_it_has_nothing(bool? answer, string? why) =>
        Assert.Equal(why, MergeRules.StopsRemoving("Sam", [Said("Alpha", false), Said("Beta", answer)]));

    [Fact]
    public void Two_are_made_one_only_when_every_part_can()
    {
        PartSaid<Yes>[] nothing = [Said("Alpha", false), Said("Beta", false)], can = [Said("Alpha", true), Said("Beta", true)];
        string? Why(PartSaid<Yes>[] holds, PartSaid<Yes>[] may, params string[] closed) => MergeRules.StopsMerging("Sam", "Samantha", holds, may, closed.ToHashSet());
        Assert.Null(Why(nothing, can));
        Assert.Null(Why([Said("Alpha", false), Said("Beta", true)], can));
        Assert.Null(Why(nothing, can, "beta"));
        // It would show what's in a closed part to somebody, on the word of one who can't see it.
        Assert.Equal("Only an adult who's in Beta can do that.", Why([Said("Alpha", false), Said("Beta", true)], can, "beta"));
        Assert.Equal("Beta has things of both Sam and Samantha that can't be put together.", Why(nothing, [Said("Alpha", true), Said("Beta", false)]));
        Assert.Equal("Beta can't be reached, so there's no telling what it has. Try again in a moment.", Why(nothing, [Said("Alpha", true), Said("Beta", null)]));
        Assert.StartsWith("Beta can't be reached", Why([Said("Alpha", false), Said("Beta", null)], can));
    }

    /// <summary>Taking an answer nobody understood for "nothing" would let someone be removed with their records.</summary>
    [Theory]
    [InlineData("""{"is":true}""", true)]
    [InlineData("""{"is":false}""", false)]
    [InlineData("{}", null)]
    [InlineData("""{"holds":true}""", null)]
    [InlineData("null", null)]
    [InlineData("[]", null)]
    [InlineData("\"no\"", null)]
    public void An_answer_in_an_unknown_shape_is_none(string body, bool? answer) => Assert.Equal(answer, PartsAboutPeople.Read<Yes>(body)?.Is);

    [Fact]
    public void Nor_is_somebody_without_a_name_an_answer()
    {
        Assert.Equal([new("p1", "Sam")], PartsAboutPeople.Read<List<PartPerson>>("""[{"id":"p1","name":"Sam"}]""")!);
        Assert.Null(PartsAboutPeople.Read<List<PartPerson>>("""[{"id":"p1"}]"""));
        Assert.Null(PartsAboutPeople.Read<List<PartPerson>>("""[{"id":"p1","name":null}]"""));
    }

    /// <summary>After everything has moved: anything that still points at them would be lost, or left with nobody, as they go.</summary>
    [Fact]
    public void The_second_goes_only_when_nothing_points_at_them()
    {
        Assert.Null(MergeRules.StopsFinishing("Sam", [Said("Alpha", false), Said("Beta", false)]));
        Assert.StartsWith("Beta has just been given something of Sam's.", MergeRules.StopsFinishing("Sam", [Said("Alpha", false), Said("Beta", true)]));
        Assert.StartsWith("Beta can't be reached", MergeRules.StopsFinishing("Sam", [Said("Alpha", false), Said("Beta", null)]));
    }

    /// <summary>Whoever asks, and either of the two, can't be the other adult.</summary>
    [Fact]
    public void A_merge_is_agreed_to_by_somebody_else()
    {
        var (pat, sam, alex) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var asked = new Foyer.Host.Data.MergeRequestEntity { KeepId = pat, OtherId = sam, AskedBy = pat };
        Assert.True(MergeRules.MayAnswer(asked, alex));
        Assert.False(MergeRules.MayAnswer(asked, pat));
        Assert.False(MergeRules.MayAnswer(asked, sam));
        // Their sign-in moved to Sam before it failed half way: they're Sam now, and still the one who asked.
        Assert.False(MergeRules.MayAnswer(new() { KeepId = sam, OtherId = pat, AskedBy = pat }, sam));
    }

    /// <summary>A part taken to know nobody, when it does, would lose what it has of someone removed.</summary>
    [Fact]
    public void Every_part_that_points_at_a_person_answers_about_people()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "Foyer.slnx"))) root = root.Parent;
        var separator = Path.DirectorySeparatorChar;
        var modules = new DirectoryInfo(Path.Combine(root.FullName, "src", "Modules")).GetDirectories()
            .Select(m => (m.Name, Text: string.Concat(m.EnumerateFiles("*.cs", SearchOption.AllDirectories).Where(f => !f.FullName.Contains($"{separator}obj{separator}")).Select(f => File.ReadAllText(f.FullName)))))
            .Where(m => PointsAtPeople().IsMatch(m.Text)).ToList();
        Assert.Contains(modules, m => m.Name == "Potager");
        Assert.Contains(modules, m => m.Name == "Tablinum");
        Assert.All(modules, m => Assert.Matches(@"AddScoped<IAboutPeople,", m.Text));
    }

    /// <summary>What the pages say moves is what does.</summary>
    [Theory]
    [InlineData(new string[0], "")]
    [InlineData(new[] { "Mise" }, "Mise")]
    [InlineData(new[] { "Mise", "Prospera", "Feeding" }, "Mise, Prospera and Feeding")]
    public void Parts_are_listed_as_someone_would_say_them(string[] parts, string said) => Assert.Equal(said, Foyer.Host.Components.PartsThatStay.List(parts));

    [Fact]
    public void A_part_says_it_answers_about_people_when_it_does()
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        IModule[] parts = [new Potager.PotagerModule(), new Tablinum.TablinumModule(), new Mise.Server.MiseModule(), new Prospera.Server.ProsperaModule(), new Feeding.Module.FeedingModule(), new Foyer.StandIns.Alpha(), new Foyer.StandIns.Beta()];
        foreach (var part in parts)
        {
            var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
            part.AddServices(services, configuration);
            Assert.Equal((part.Info.Id, services.Any(s => s.ServiceType == typeof(IAboutPeople))), (part.Info.Id, part.Info.AboutPeople));
        }
    }

    [GeneratedRegex("""REFERENCES\s+home\.people|principalSchema: "home",\s+principalTable: "people"|person_id\b[^;]*home\.people""")]
    private static partial Regex PointsAtPeople();
}
