namespace Mise.Server.Notifications;

/// <summary>
/// Every kind of notification Mise sends, in the order Foyer's notifications page shows them. One added here is its own switch there,
/// on or off by its own default until a person says.
/// </summary>
public static class NotificationKinds
{
    public static readonly NotificationKind StartBy = new("start_by", "Time to start cooking",
        "15 minutes before a planned meal with a serve time needs starting, and again when it does. Goes to its cooks, or to everyone when nobody's named.", Urgent: true, GoodFor: TimeSpan.FromMinutes(10));

    public static readonly NotificationKind CookTimers = new("cook_timers", "Timers and the oven",
        "When a cook-mode or kitchen timer is done, and when the oven or air fryer needs turning on, up, down or off, so you hear it with the phone locked.", Urgent: true, GoodFor: TimeSpan.FromMinutes(5));

    public static readonly NotificationKind PlanActivity = new("plan_activity", "Plan changes",
        "When someone suggests a meal, votes, or a parent picks one. Never for what you did yourself.");

    public static readonly NotificationKind Thaw = new("thaw", "Thaw from the freezer",
        "Before a planned freezer meal: time to move it to the fridge. Big things like a lasagne can take two days. Goes to its cooks, or to everyone when nobody's named.",
        Lead: new(1, new TimeOnly(17, 0)), GoodFor: TimeSpan.FromHours(12));

    public static IReadOnlyList<NotificationKind> All { get; } = [StartBy, CookTimers, PlanActivity, Thaw];
}
