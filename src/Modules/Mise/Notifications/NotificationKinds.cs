namespace Mise.Server.Notifications;

/// <summary>
/// Every kind of notification Mise sends, in the order Foyer's notifications page shows them. One added here is its own switch there,
/// on or off by its own default until a person says.
/// </summary>
public static class NotificationKinds
{
    public static readonly NotificationKind StartBy = new("start_by", "Time to start cooking",
        "A little before a planned meal with a serve time needs starting, and again when it does. How long before is yours to set, under Mise’s settings. Goes to its cooks, or to everyone when nobody's named. The last part of something you're cooking over days without planning it counts too, once.", Urgent: true, GoodFor: MiseSettings.StartByWorth.Usually(), ListedFor: TimeSpan.FromMinutes(MiseSettings.StartByAhead.Usually())) { AnyHour = true };

    public static readonly NotificationKind EarlySteps = new("early_steps", "Early steps",
        "When part of a planned meal is done days before it: making Saturday's dough on Wednesday, or putting something in to marinate. The same for something you're cooking over days without planning it. How long before, and at what time of day, are yours to set, under Mise’s settings. Goes to its cooks, or to everyone when nobody's named.",
        GoodFor: MiseSettings.EarlyStepsWorth.Usually(), ListedFor: TimeSpan.FromDays(1)) { AnyHour = true };

    public static readonly NotificationKind CookTimers = new("cook_timers", "Timers and the oven",
        "When a cook-mode or kitchen timer is done, and when the oven or air fryer needs turning on, up, down or off, so you hear it with the phone locked.", Urgent: true, GoodFor: MiseSettings.TimersWorth.Usually(), ListedFor: TimeSpan.FromHours(1)) { AnyHour = true };

    public static readonly NotificationKind PlanActivity = new("plan_activity", "Plan changes",
        "When someone suggests a meal, votes, or someone picks one. Never for what you did yourself. Only on your phone: the plan shows it.", GoodFor: MiseSettings.PlanNewsWorth.Usually(), ListedFor: TimeSpan.Zero);

    public static readonly NotificationKind Thaw = new("thaw", "Thaw from the freezer",
        "Before a planned freezer meal: time to move it to the fridge. Big things like a lasagne can take two days. Goes to its cooks, or to everyone when nobody's named.",
        Lead: new(1, new TimeOnly(17, 0)), GoodFor: MiseSettings.ThawWorth.Usually(), ListedFor: MiseSettings.ThawWorth.Usually()) { AnyHour = true };

    public static IReadOnlyList<NotificationKind> All { get; } = [StartBy, EarlySteps, CookTimers, PlanActivity, Thaw];
}
