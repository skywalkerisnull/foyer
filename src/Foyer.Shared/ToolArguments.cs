namespace Foyer;

/// <summary>
/// What an argument of an assistant's tool is the id of, where its name doesn't say: <c>id</c>, or <c>madeFrom</c> for foods. <c>medicineId</c> and <c>foodIds</c> say it themselves.
/// Only for ids that are numbers, which are different things' ids at once. A draft shows the name instead, which has to have come from an answer that says what kind of
/// thing it is: in a list or a thing called that (<c>"foods": [{"id": 3, "name": "Egg"}]</c>), beside it (<c>medicineId</c> and <c>medicineName</c>), or asked for by an id with this on it.
/// </summary>
/// <param name="kind">One of them, as the answers call them: "food".</param>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class IdOfAttribute(string kind) : Attribute
{
    public string Kind { get; } = kind;
}

/// <summary>
/// On the argument that says when something happened, when leaving it out means now. What a person has to say yes to may wait for a day, so Foyer writes the time in when it's
/// suggested, as <c>2026-12-27T14:30:00+10:00</c>, and shows it. A tool that's run at once is given what the assistant gave.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class NowIfLeftOutAttribute : Attribute;
