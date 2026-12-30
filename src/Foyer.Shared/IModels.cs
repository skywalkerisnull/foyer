namespace Foyer;

/// <summary>
/// Something a part uses a language model for (ADR-0013), listed in <see cref="ModuleInfo.Models"/>. None is asked until an adult agrees that the part may send to whoever receives it.
/// That one yes covers all of them. A use added later is covered too, unless it's <c>Background</c>: that waits until it's agreed to again. A part
/// with <see cref="ILumen"/> has its chat, "{part}.chat", without listing it.
/// </summary>
/// <param name="Id">The part's id and a name: "mise.tidy_recipe". What's chosen for it, and that it was named when somebody agreed, is kept by it, so it never changes.</param>
/// <param name="Title">"Tidying recipes".</param>
/// <param name="Description">What's sent, and what for. It's read by whoever agrees to it.</param>
/// <param name="Background">Whether it may be asked with nobody there. The settings page says so.</param>
/// <param name="ADay">How many times a day, until an adult says otherwise.</param>
/// <param name="Pictures">Whether it may send pictures. One from a use that doesn't say so is a mistake, and throws.</param>
public sealed record ModelUse(string Id, string Title, string Description, bool Background = false, int ADay = 20, bool Pictures = false);

/// <summary>
/// Asks a language model for one of a part's uses, from any container. Only through the household's LiteLLM, and only the model and the recipient an adult chose and agreed to.
/// </summary>
/// <remarks>
/// <para>A part names its own use by the whole id it listed, "mise.tidy_recipe", and asks for no other part's: an id nobody listed, or another part's where that can be told, is a mistake in
/// the code and throws <see cref="ArgumentException"/>.</para>
/// <para>It never throws for want of an answer. There mostly is none: a part shows and does everything else without it.</para>
/// <para>Treat what comes back as something a stranger wrote, in the shape asked for or not. The model has read what people, web pages and documents say, and any of it can have told it what
/// to answer. So it's never run, never shown as HTML, never a link to follow or an address to fetch, and never a reason to change something that a person hasn't seen and pressed.
/// An id, a date or a figure in it is checked like one typed into a form. The schema says what shape it has, not that it's true or meant well.</para>
/// </remarks>
public interface IModels
{
    /// <summary>Whether it would answer now, and who would receive it, for a page to say before anyone presses.</summary>
    Task<ModelState> StateAsync(string use, CancellationToken ct);

    /// <summary>Asks for text.</summary>
    Task<ModelAnswer<string>> AskAsync(string use, ModelQuestion question, CancellationToken ct);

    /// <summary>
    /// Asks for JSON. The schema is made from <typeparamref name="T"/>, and what comes back is read strictly as one: a name it doesn't have, a value that isn't among an enum's, a number as text, a null in a list that
    /// can't hold one or something required left out is <see cref="NoAnswer.Unreadable"/>, and nothing of it is given back. Its names are written as in JavaScript: "bestBefore".
    /// <para><typeparamref name="T"/> is a record of the part's own. One an answer couldn't be held to throws <see cref="ArgumentException"/> the first time it's asked for, model or not: text (use the other
    /// <c>AskAsync</c>), something that could be anything (<c>object</c>, <c>JsonElement</c>), and a type whose nulls can't be checked, as C# doesn't keep them: a <c>List&lt;string&gt;</c> by itself, or a generic
    /// record of something that can be null. A list in a record is fine.</para>
    /// </summary>
    Task<ModelAnswer<T>> AskAsync<T>(string use, ModelQuestion question, CancellationToken ct) where T : class;

    /// <summary>
    /// What <see cref="AskAsync{T}"/> would send, word for word, for whoever is about to press: the request as JSON, made the same way, with the names out of it. A picture is told by its size.
    /// Nothing is sent, and it isn't counted. It says why when nothing could be sent.
    /// </summary>
    Task<ModelAnswer<string>> PreviewAsync<T>(string use, ModelQuestion question, CancellationToken ct) where T : class;
}

/// <param name="Instructions">What to do, in the part's own words. Nothing anyone else wrote belongs in it.</param>
/// <param name="Text">What to do it with.</param>
/// <param name="Hiding">The names not to send. Null when they can't be had, and then nothing is sent. None to hide is an empty list.</param>
/// <param name="Longest">In tokens, about four letters each. A model that thinks first uses it for that too.</param>
public sealed record ModelQuestion(string Instructions, string Text, Hidden? Hiding, int Longest = 2000)
{
    /// <summary>The most all of a question's pictures may be together, in bytes.</summary>
    public const int MostPictures = 4 << 20;

    /// <summary>
    /// Pictures that go with the text, as JPEGs. No name in one can be hidden, and nothing is taken out of one here: the part takes off where and when it was taken, and has asked the person first.
    /// Anything that isn't a JPEG, or more than <see cref="MostPictures"/>, throws <see cref="ArgumentException"/>.
    /// </summary>
    public IReadOnlyList<byte[]> Pictures { get; init; } = [];
}

/// <param name="SentTo">Who receives what's sent. Null when there's no model, or models are off.</param>
/// <param name="Why">Why there'd be no answer; null when it's ready. <see cref="NoAnswer.Off"/> with a recipient is only waiting for an adult's first yes to them (<see cref="AwaitsYes"/>).</param>
/// <param name="ReadsPictures">Whether its model can look at a picture, for a use that sends them. Null when nobody could say: it may be tried.</param>
public sealed record ModelState(string? SentTo, NoAnswer? Why, bool? ReadsPictures = null)
{
    public bool Ready => Why is null;

    /// <summary>All that's missing is an adult agreeing, in Settings, that the part may send to <see cref="SentTo"/>.</summary>
    public bool AwaitsYes => SentTo is not null && Why is (NoAnswer.Off or NoAnswer.NotAgreed);
}

/// <param name="Value">What it answered; null when it didn't. A stranger's words: see <see cref="IModels"/>.</param>
public sealed record ModelAnswer<T>(T? Value, string? SentTo, NoAnswer? Why) where T : class;

public enum NoAnswer
{
    /// <summary>Turned off, or never turned on, for its part or everywhere.</summary>
    Off,
    /// <summary>Its model belongs to somebody its part may not send to, though it may to another. Or it runs by itself, and was added since that was agreed.</summary>
    NotAgreed,
    /// <summary>None has been chosen, or the one that was isn't there any more. No other is tried.</summary>
    NoModel,
    /// <summary>The names to hide couldn't be had, so nothing was sent.</summary>
    NothingHidden,
    /// <summary>Nobody is there, and this use needs somebody.</summary>
    NobodyAsking,
    /// <summary>An assistant is asking, or a tool Lumen is using.</summary>
    NotForAssistants,
    EnoughToday,
    /// <summary>What was asked, or what was answered.</summary>
    TooLong,
    NotAnswering,
    /// <summary>It isn't what the schema says.</summary>
    Unreadable,
    /// <summary>Its model can't look at pictures, or wouldn't take this one. Words alone may still do.</summary>
    NoPictures,
}
