using OrthoFlowAI.Application.Messaging;

namespace OrthoFlowAI.Infrastructure.Services;

public enum ReminderSlot { None, Days7, Days3, Day1, Hours2 }

/// <summary>When appointment reminders and "you missed your appointment" messages go out.</summary>
public static class ReminderSchedule
{
    /// <summary>No messages to patients between 11 pm and 7 am clinic time.</summary>
    public const int QuietFromHour = 23;
    public const int QuietUntilHour = 7;

    /// <summary>An appointment counts as missed this long after it should have ended (time for reception to mark it).</summary>
    public static readonly TimeSpan MissedAfter = TimeSpan.FromHours(3);

    /// <summary>Older unmarked appointments are left alone (no message about something a week ago).</summary>
    public static readonly TimeSpan MissedLookBack = TimeSpan.FromDays(2);

    public static bool IsQuietHours(DateTime nowUtc, string? timeZoneId = null)
    {
        var hour = PatientMessages.ToLocal(nowUtc, timeZoneId).Hour;
        return hour >= QuietFromHour || hour < QuietUntilHour;
    }

    /// <summary>
    /// The reminder due now, if any. Each window is wide enough to be caught by a job that runs every
    /// 15 minutes, and the nearest unsent reminder wins.
    /// </summary>
    public static ReminderSlot Due(DateTime appointmentUtc, DateTime nowUtc,
        bool sent7Days, bool sent3Days, bool sent1Day, bool sent2Hours)
    {
        var until = appointmentUtc - nowUtc;
        if (until <= TimeSpan.Zero) return ReminderSlot.None;
        if (until <= TimeSpan.FromHours(2) && until > TimeSpan.FromMinutes(60) && !sent2Hours) return ReminderSlot.Hours2;
        if (until <= TimeSpan.FromDays(1) && until > TimeSpan.FromHours(12) && !sent1Day) return ReminderSlot.Day1;
        if (until <= TimeSpan.FromDays(3) && until > TimeSpan.FromDays(2.5) && !sent3Days) return ReminderSlot.Days3;
        if (until <= TimeSpan.FromDays(7) && until > TimeSpan.FromDays(6.5) && !sent7Days) return ReminderSlot.Days7;
        return ReminderSlot.None;
    }

    /// <summary>Still "scheduled" well after it should have ended, and recent enough to follow up.</summary>
    public static bool LooksMissed(DateTime appointmentUtc, int durationMinutes, DateTime nowUtc)
    {
        var end = appointmentUtc.AddMinutes(Math.Max(durationMinutes, 30));
        return end + MissedAfter < nowUtc && appointmentUtc > nowUtc - MissedLookBack;
    }
}
