namespace Foyer.Host.Accounts;

/// <summary>What would give an account away for good (docs/design/accounts.md, "Sessions, and asking again").</summary>
internal enum Act
{
    AddWay,
    RemoveWay,
    NewRecoveryCodes,
    /// <summary>The codes on their paper are no good without it.</summary>
    ChangeUsername,
    /// <summary>An adult gives somebody else's place at home a new account.</summary>
    LetBackIn,
    /// <summary>Something of Foyer's outside these pages, which goes by when they last showed it (<see cref="FreshRequirement"/>).</summary>
    GoOn,
    /// <summary>Comes with closing one (step 8).</summary>
    CloseAccount,
}

/// <summary>"Is it still you?" How long showing who they are is good for, in this one place.</summary>
internal static class AskAgain
{
    /// <summary>
    /// None at all: each of these asks every time, and the answer is good for that one act. All of Foyer is at one address, so a script that got into any page could wait for somebody to show who they
    /// are and use the minutes after it.
    /// </summary>
    public static TimeSpan GoodFor(Act act) => act switch
    {
        Act.AddWay or Act.RemoveWay or Act.NewRecoveryCodes or Act.ChangeUsername or Act.LetBackIn or Act.GoOn or Act.CloseAccount => TimeSpan.Zero,
        _ => throw new ArgumentOutOfRangeException(nameof(act)),
    };

    /// <summary>Whether they have to show it now.</summary>
    public static bool Asks(Act act, SessionEntity session, DateTimeOffset now) =>
        // Zero is always, even when the container that wrote it down has a clock a little ahead of this one's.
        GoodFor(act) <= TimeSpan.Zero || now - session.ProvedAt >= GoodFor(act);
}
