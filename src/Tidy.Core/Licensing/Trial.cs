namespace Tidy.Core.Licensing;

/// <summary>
/// Pro for everyone in the first week after Tidy first opens. It is local, a date in settings.json,
/// so someone determined can reset it; that is accepted to keep Tidy offline.
/// </summary>
public static class Trial
{
    public static readonly TimeSpan Length = TimeSpan.FromDays(7);

    // A clock that ran a little fast on the first day and was then corrected shouldn't cost the trial.
    private static readonly TimeSpan ClockSlack = TimeSpan.FromDays(1);

    public static DateTime EndsUtc(DateTime startedUtc) => startedUtc + Length;

    /// <summary>A clock set back more than a day before the trial started ends it, so moving the date back can't stretch it.</summary>
    public static bool IsActive(DateTime? startedUtc, DateTime nowUtc) =>
        startedUtc is { } started && nowUtc >= started - ClockSlack && nowUtc < EndsUtc(started);

    /// <summary>Whole days left, counting a part day as one: 7 right after it starts, 1 on the last day, 0 once it ends.</summary>
    public static int DaysLeft(DateTime? startedUtc, DateTime nowUtc) =>
        IsActive(startedUtc, nowUtc) ? Math.Min(Length.Days, (int)Math.Ceiling((EndsUtc(startedUtc!.Value) - nowUtc).TotalDays)) : 0;
}
