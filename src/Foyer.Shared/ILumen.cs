namespace Foyer;

/// <summary>
/// What a part adds to Lumen (ADR-0011), on its <see cref="IModule"/>: only a part with it, and with tools, can be turned on there. Everything in it may be left as it is.
/// Where the part has a permission called "{part}.lumen", only those who have it are answered from here.
/// It's used in the front, wherever the part runs, so it uses only what <see cref="IModule.AddClient"/> adds.
/// </summary>
public interface ILumen
{
    /// <summary>What Lumen should know and keep to here, besides <see cref="IModule.ToolsGuide"/>, which it's given too.</summary>
    string? LumenGuide => null;

    /// <summary>Two or three things worth asking, as someone would say them.</summary>
    IReadOnlyList<string> Questions => [];

    /// <summary>The same, where they depend on who's asking or are about something. By itself each of <see cref="Questions"/>, which is sent as it's pressed.</summary>
    IReadOnlyList<LumenStarter> Starters(IServiceProvider services, System.Security.Claims.ClaimsPrincipal user) => [.. Questions.Select(q => new LumenStarter(q))];

    /// <summary>Which of its records Lumen can look up and so send, in a sentence or two, for whoever agrees to it.</summary>
    string? Sends => null;

    /// <summary>The names that never go to the model, such as a child's. Asked before each answer, as the person asking. When it can't be had nothing is sent, and there's no answer until it can.</summary>
    Task<Hidden?> HidingAsync(IServiceProvider services, CancellationToken ct) => Task.FromResult<Hidden?>(null);

    /// <summary>Whether Lumen may be given one of the part's tools at all. A part that names those it may have, rather than those it mayn't, isn't caught out by one added later.</summary>
    bool MayUse(string tool, ISettings settings) => true;

    /// <summary><see cref="LumenGuide"/>, where it goes by what a home has chosen.</summary>
    string? GuideNow(ISettings settings) => LumenGuide;

    /// <summary>
    /// Why Lumen may not suggest this change, for the model to go by, or null. Asked as it's drafted and again as it's pressed, as the person asking. A part whose rule is that something is never
    /// suggested says so here: a yes to a draft isn't the same as somebody choosing it themselves.
    /// </summary>
    /// <param name="user">Who is asking, with what they may do. Lumen isn't in any one part, so a part's own service for that may know of nothing.</param>
    /// <param name="asks">What the tool would ask first, if anything (<see cref="AsksFirstAttribute"/>).</param>
    Task<string?> RefuseAsync(IServiceProvider services, System.Security.Claims.ClaimsPrincipal user, string tool, IReadOnlyDictionary<string, System.Text.Json.JsonElement> arguments, string? asks, CancellationToken ct) => Task.FromResult<string?>(null);

    /// <summary>A line under the box, wherever a question is asked from this part.</summary>
    string? Note => null;

    /// <summary>
    /// What a page of the part's asked about (ADR-0022): the records that go with the question, as the person would see them in the part. Read through the part's API as whoever is asking.
    /// Foyer shows all of it before anything is sent, and sends just that. Null when there's no such thing, or it isn't theirs.
    /// </summary>
    /// <param name="about">The part's own code for it, from an address (<see cref="AskLumen"/>). Anyone can write one: it's looked up, and never repeated.</param>
    Task<LumenSeen?> SeenAsync(IServiceProvider services, string about, CancellationToken ct) => Task.FromResult<LumenSeen?>(null);
}

/// <summary>Something to begin with.</summary>
/// <param name="Text">One that ends with a colon is for them to finish, so it's put in the box and not sent.</param>
/// <param name="About">What it's about (<see cref="ILumen.SeenAsync"/>): that's shown first, with the question in the box.</param>
public sealed record LumenStarter(string Text, string About = "")
{
    public bool Fills => About.Length > 0 || Text.TrimEnd().EndsWith(':');
}

/// <summary>What Lumen is given with a question, and all it's given with it. Foyer cuts one that's too long, before it's shown.</summary>
/// <param name="Label">What it is, in the part's words: "Timeline".</param>
/// <param name="Range">What it's over: "last 30 days".</param>
/// <param name="Question">What someone would mostly ask of it. It's put in the box, for them to change or send.</param>
/// <param name="Totals">"feeds" and how many. Those that are none are left out.</param>
/// <param name="Lines">One for each record, the latest first.</param>
/// <param name="Notes">What has to be known of it whatever is asked: what's left out, or what mustn't be suggested.</param>
public sealed record LumenSeen(string Label, string Range, string Question, IReadOnlyList<(string Name, int Amount)> Totals, IReadOnlyList<string> Lines, IReadOnlyList<string> Notes);

/// <summary>Whether a part's pages offer someone Lumen, for <see cref="AskLumen"/>. The same in every container.</summary>
public interface ILumenThere
{
    /// <summary>They may ask it there, and it's on in the part or they're an adult, who can turn it on where it's asked: nobody has to know of a setting to find it.</summary>
    Task<bool> ShowsAsync(string part, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct = default);
}

/// <summary>Names a model is never told. Foyer swaps each for something like "mise-child-1", however it's spelt, and puts it back in what comes from the model.</summary>
/// <param name="Kind">What they are, in one lower-case word: "child".</param>
public sealed record Hidden(string Kind, IReadOnlyCollection<string> Names);
