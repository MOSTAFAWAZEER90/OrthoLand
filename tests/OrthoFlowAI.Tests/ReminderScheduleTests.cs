using OrthoFlowAI.Application.Messaging;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Tests;

public class ReminderScheduleTests
{
    // 2026-12-08 10:00 UTC = 12:00 in Cairo.
    private static readonly DateTime Now = new(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);

    private static ReminderSlot Due(TimeSpan until, bool s7 = false, bool s3 = false, bool s1 = false, bool s2 = false) =>
        ReminderSchedule.Due(Now + until, Now, s7, s3, s1, s2);

    [Fact] public void Two_hours_before() => Assert.Equal(ReminderSlot.Hours2, Due(TimeSpan.FromMinutes(100)));
    [Fact] public void A_day_before() => Assert.Equal(ReminderSlot.Day1, Due(TimeSpan.FromHours(20)));
    [Fact] public void Three_days_before() => Assert.Equal(ReminderSlot.Days3, Due(TimeSpan.FromDays(2.8)));
    [Fact] public void A_week_before() => Assert.Equal(ReminderSlot.Days7, Due(TimeSpan.FromDays(6.8)));
    [Fact] public void Nothing_between_windows() => Assert.Equal(ReminderSlot.None, Due(TimeSpan.FromDays(5)));
    [Fact] public void Already_sent_is_not_sent_again() => Assert.Equal(ReminderSlot.None, Due(TimeSpan.FromHours(20), s1: true));
    [Fact] public void Past_appointment_gets_nothing() => Assert.Equal(ReminderSlot.None, Due(TimeSpan.FromMinutes(-5)));

    [Fact]
    public void Every_window_is_caught_by_a_15_minute_job()
    {
        // Walk an appointment from 8 days away to its start in 15-minute steps: each reminder fires once.
        var appt = Now.AddDays(8);
        bool s7 = false, s3 = false, s1 = false, s2 = false;
        var fired = new List<ReminderSlot>();
        for (var t = Now; t < appt; t = t.AddMinutes(15))
        {
            var slot = ReminderSchedule.Due(appt, t, s7, s3, s1, s2);
            if (slot == ReminderSlot.None) continue;
            fired.Add(slot);
            s7 |= slot == ReminderSlot.Days7; s3 |= slot == ReminderSlot.Days3; s1 |= slot == ReminderSlot.Day1; s2 |= slot == ReminderSlot.Hours2;
        }
        Assert.Equal([ReminderSlot.Days7, ReminderSlot.Days3, ReminderSlot.Day1, ReminderSlot.Hours2], fired);
    }

    [Theory]
    [InlineData(21, 0, true)]   // 23:00 Cairo
    [InlineData(3, 0, true)]    // 05:00 Cairo
    [InlineData(5, 30, false)]  // 07:30 Cairo
    [InlineData(18, 0, false)]  // 20:00 Cairo: evening clinics still get reminders
    public void Quiet_hours_are_cairo_night(int utcHour, int minute, bool quiet) =>
        Assert.Equal(quiet, ReminderSchedule.IsQuietHours(new DateTime(2026, 12, 8, utcHour, minute, 0, DateTimeKind.Utc)));

    [Fact]
    public void Not_missed_right_after_it_starts() =>
        Assert.False(ReminderSchedule.LooksMissed(Now.AddHours(-1), 30, Now));

    [Fact]
    public void Missed_hours_after_it_should_have_ended() =>
        Assert.True(ReminderSchedule.LooksMissed(Now.AddHours(-4), 30, Now));

    [Fact]
    public void Old_appointments_are_left_alone() =>
        Assert.False(ReminderSchedule.LooksMissed(Now.AddDays(-5), 30, Now));

    [Fact]
    public void Missed_message_is_arabic_and_names_the_clinic()
    {
        var msg = PatientMessages.MissedAppointment("منى", "عيادة النور", Now, "ar");
        Assert.Equal(PatientMessageKind.MissedAppointment, msg.Kind);
        Assert.Contains("عيادة النور", msg.Text);
        Assert.Contains("ميعاد جديد", msg.Text);
    }
}
