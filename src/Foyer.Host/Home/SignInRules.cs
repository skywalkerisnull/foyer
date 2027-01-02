using Foyer.Host.Data;

namespace Foyer.Host.Home;

public enum SignInAnswer
{
    /// <summary>It's someone's here.</summary>
    Known,
    /// <summary>It's someone's by its lasting id, under another subject than the one written down. Signing in writes it down; a session or token from before doesn't.</summary>
    Moved,
    /// <summary>Not known, and it could be one of several people: they say which.</summary>
    Asks,
    /// <summary>Not known, and there's nobody it could be: they become a new person.</summary>
    New,
    /// <summary>Its subject is somebody's, and it isn't them.</summary>
    Refused,
}

/// <summary>A sign-in someone has. The issuer and lasting id are null until a sign-in has said them.</summary>
public sealed record KnownSignIn(Guid PersonId, string Subject, string? Issuer, string? ObjectId)
{
    /// <summary>Their membership, where it was asked for. Null for one who has none.</summary>
    internal Auth.Place? Place { get; init; }
}

/// <summary>Whose a sign-in is (ADR-0014). Never by name.</summary>
public static class SignInRules
{
    /// <param name="someoneItCouldBe">There's a person for whom <see cref="CouldBe"/>.</param>
    public static (SignInAnswer Answer, Guid? Person) Whose(SignIn signIn, IReadOnlyCollection<KnownSignIn> known, bool someoneItCouldBe)
    {
        // Subjects are one each here, so there's one at most.
        var bySubject = known.FirstOrDefault(k => k.Subject == signIn.Subject);
        if (bySubject is not null) return Fits(bySubject, signIn) ? (SignInAnswer.Known, bySubject.PersonId) : (SignInAnswer.Refused, null);
        if (signIn is { Issuer: not null, ObjectId: not null } && known.FirstOrDefault(k => k.Issuer == signIn.Issuer && k.ObjectId == signIn.ObjectId) is { } byId) return (SignInAnswer.Moved, byId.PersonId);
        return (someoneItCouldBe ? SignInAnswer.Asks : SignInAnswer.New, null);
    }

    /// <summary>What isn't known yet can't differ: that's how those from before issuers were kept stay themselves.</summary>
    private static bool Fits(KnownSignIn known, SignIn signIn) =>
        (known.Issuer is null || signIn.Issuer is null || known.Issuer == signIn.Issuer) && (known.ObjectId is null || signIn.ObjectId is null || known.ObjectId == signIn.ObjectId);

    /// <summary>Whether this sign-in is the one that did it, whoever's it is now, and under another subject since.</summary>
    public static bool DidIt(MergeEntity merge, SignInEntity signIn) =>
        Whose(new SignIn(signIn.Subject, "", true, signIn.Issuer, signIn.ObjectId), [new KnownSignIn(merge.PersonId, merge.BySubject, merge.ByIssuer, merge.ByObjectId)], false).Answer is SignInAnswer.Known or SignInAnswer.Moved;

    /// <summary>Moving one's own sign-in to a person already here takes their place on one's own word, as choosing it at first does: another adult is asked.</summary>
    /// <param name="named">The server's settings name whoever is asking (<see cref="LettingIn.MayEnter"/>).</param>
    public static bool WaitsForAnother(bool own, bool toSomeoneHere, bool named) => own && toSomeoneHere && !named;

    /// <summary>
    /// Whether they may move it on nobody's say-so but their own: their own, to a new person, which is nobody's place. A child only gives up what nobody
    /// has confirmed, so they can take back a mistake and no more.
    /// </summary>
    /// <param name="isNew">Nobody has confirmed them as someone new (<see cref="IsNew"/>), so there's no place to give up.</param>
    public static bool MayGiveUp(bool own, bool toSomeoneHere, bool adult, bool unconfirmed, bool isNew) => own && !toSomeoneHere && !isNew && (adult || unconfirmed);

    /// <summary>
    /// Whether an unconfirmed sign-in is one that said it's nobody here, when there was somebody it could have been. Its person was added for it, in the same moment; one who was
    /// chosen was here before. The adults look at both: "I'm not here yet" would otherwise be the way round what one of them closed.
    /// </summary>
    public static bool IsNew(DateTimeOffset personAdded, DateTimeOffset linked) => (linked - personAdded).Duration() < TimeSpan.FromMilliseconds(1);

    /// <summary>
    /// Whether an adult may say whose a sign-in is. Never their own, even when they're the only adult: they may have removed the others to be so. One who
    /// isn't confirmed themselves may speak for others only when nobody else can, so a home with one adult isn't stuck.
    /// </summary>
    /// <param name="own">It's their own sign-in.</param>
    /// <param name="unconfirmed">Nobody has confirmed them.</param>
    /// <param name="anotherCan">There's another adult who signs in and is confirmed.</param>
    public static bool MaySay(bool own, bool unconfirmed, bool named, bool anotherCan) => named || (!own && (!unconfirmed || !anotherCan));

    /// <summary>Whether someone signing in, not known, could be this person.</summary>
    public static bool CouldBe(PersonEntity person, bool adult) =>
        person.Subject is null && !person.NeverSignsIn && HouseholdRecords.KindOf(person) == (adult ? MembershipEntity.Adult : MembershipEntity.Child);
}
