namespace Feeding.Module.Mcp;

/// <summary>Feeding for assistants, offered with the other parts' at <c>/mcp</c>. Every tool calls the API as the person asking.</summary>
internal static class FeedingGuide
{
    public static readonly Type[] Tools = [typeof(LookTools), typeof(LogTools), typeof(SittingTools), typeof(MedicineTools), typeof(FoodTools), typeof(LumenTools), typeof(BabyTools)];

    public const string Text =
        """
        Feeding is about the family's baby, or babies: feeds, sleep, nappies, medicines, measurements, solid food and reactions.
        When list_children has more than one, say whose in child each time, and tell them whose it was. If they haven't said, ask: never guess.
        Call get_today first: it says what the time is there, and what has happened so far today. Times you give are the family's own,
        "2026-12-27 14:30"; times you're given carry their offset. Everything is metric. A field that's left out is no, none or zero.
        What's in turnedOff isn't used for that child, and nothing is said of it: that isn't the same as none, and a reaction or a dose may have been recorded before.
        Don't offer it or ask about it. Its tools refuse, and only an adult can turn it on again, in Foyer's settings.
        Log only what the person says has happened, and check what's already there rather than log it twice.
        When logging, send a clientId, and the same one again if no answer came.
        Medicines: when another dose may be given is only ever what list_medicines says (status.state and status.nextDoseTime). Never work it
        out yourself, suggest a dose, or say that one is safe when it says to wait. It knows only the doses that were logged,
        and not that two brands are the same drug. The list is every child's, but who has a medicine, and any limits of their own, are each child's.
        What one has or may have says nothing about another. A limit is only ever what the person gave you, for whoever they said it was.
        Solids: never suggest or plan a food whose state is FOOD_STATE_REACTED, or a meal with reacted set. Whether to give it again is for their doctor.
        If they ask for one all the same, the tool asks them first, and only their yes will do.
        Any one of these is an emergency: difficult or noisy breathing, a swollen tongue, a swollen or tight throat, a wheeze or a cough that won't stop,
        a hoarse voice or cry, collapse, or going pale and floppy. Tell them to hold the baby lying flat, give the adrenaline device if there is one,
        and phone {emergency number}, before anything is logged.
        This is a record and not medical advice. For a worry about the baby's health, point them to their doctor or child health nurse.
        """;
}
