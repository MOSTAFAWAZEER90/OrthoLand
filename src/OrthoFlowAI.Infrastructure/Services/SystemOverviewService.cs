using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Application.Messaging;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Settings;

namespace OrthoFlowAI.Infrastructure.Services;

/// <summary>
/// Lets the site owner follow all the clinics. Everything here is counts, money and who did what:
/// a patient's name, file or medical value never leaves their clinic through it.
/// </summary>
public class SystemOverviewService(ApplicationDbContext db, IOptions<SubscriptionPriceSettings> prices)
{
    /// <summary>A clinic nobody used for this long is worth a call.</summary>
    public const int QuietDays = 14;

    /// <summary>The only changed values shown outside the clinic: they say what happened, not to whom or with what result.</summary>
    private static readonly HashSet<string> ShownFields = ["Status", "PaymentStatus", "SubscriptionStatus", "SubscriptionPlan", "IsActive"];

    private static readonly string Patient = nameof(UserRole.Patient);

    public async Task<SystemOverview> OverviewAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var (dayStart, dayEnd, monthStart) = Periods();

        var clinics = await db.Clinics.AsNoTracking().ToListAsync(ct);
        var appointments = await db.Appointments.AsNoTracking().Where(a => a.AppointmentDate >= dayStart && a.AppointmentDate < dayEnd)
            .GroupBy(a => new { a.ClinicId, a.Status }).Select(g => new { g.Key.ClinicId, g.Key.Status, Count = g.Count() }).ToListAsync(ct);
        var coming = appointments.Where(a => a.Status != AppointmentStatus.Cancelled).ToList();
        var money = await db.Payments.AsNoTracking().Where(p => p.PaymentDate >= dayStart && p.PaymentDate < dayEnd)
            .GroupBy(p => p.ClinicId).Select(g => new { ClinicId = g.Key, Sum = g.Sum(p => p.Amount) }).ToDictionaryAsync(x => x.ClinicId, x => x.Sum, ct);
        var seen = await LastSeenAsync(null, ct);
        var billing = await BillingAsync(clinics, now, ct);

        var staffInToday = await db.Users.AsNoTracking().CountAsync(u => u.ClinicId != null && u.Role != Patient
            && (u.LastLoginAt >= dayStart || db.RefreshTokens.Any(t => t.UserId == u.Id && t.CreatedAt >= dayStart)), ct);
        var income = await db.SubscriptionPayments.IgnoreQueryFilters().AsNoTracking()
            .Where(p => !p.IsDeleted && p.Status == SubscriptionPaymentStatus.Paid && p.PaidAt >= monthStart).SumAsync(p => p.AmountCents, ct);

        var alerts = new List<ClinicAlert>();
        foreach (var c in clinics)
        {
            void Alert(string kind, int days = 0) => alerts.Add(new ClinicAlert { ClinicId = c.Id, ClinicName = c.Name, Kind = kind, Days = days });

            var bill = billing[c.Id];
            if (bill.State == BillingStates.Stopped) continue; // the site owner's own decision
            if (bill.State == BillingStates.Unpaid) { Alert(ClinicAlertKinds.Ended, Math.Max(0, -(bill.DaysLeft ?? 0))); continue; }
            if (bill.State == BillingStates.Grace) { Alert(ClinicAlertKinds.Grace, Math.Max(0, bill.DaysLeft ?? 0)); continue; }
            if (bill.DaysLeft <= SubscriptionRules.WarnDays) { Alert(ClinicAlertKinds.EndingSoon, Math.Max(0, bill.DaysLeft.Value)); continue; }
            var quietSince = seen.TryGetValue(c.Id, out var last) ? last : c.CreatedAt;
            if (quietSince < now.AddDays(-QuietDays)) Alert(ClinicAlertKinds.Quiet, (int)(now - quietSince).TotalDays);
        }

        return new SystemOverview
        {
            AppointmentsToday = coming.Sum(a => a.Count),
            AppointmentsDoneToday = coming.Where(a => a.Status == AppointmentStatus.Completed).Sum(a => a.Count),
            MoneyToday = money.Values.Sum(),
            MoneyThisMonth = await db.Payments.Where(p => p.PaymentDate >= monthStart && p.PaymentDate < dayEnd).SumAsync(p => p.Amount, ct),
            NewPatientsThisMonth = await db.Patients.CountAsync(p => p.CreatedAt >= monthStart, ct),
            StaffInToday = staffInToday,
            NewClinicsThisMonth = clinics.Count(c => c.CreatedAt >= monthStart),
            SubscriptionIncomeThisMonth = income / 100m,
            Clinics = clinics.Select(c => new ClinicPulse
            {
                ClinicId = c.Id,
                AppointmentsToday = coming.Where(a => a.ClinicId == c.Id).Sum(a => a.Count),
                MoneyToday = money.GetValueOrDefault(c.Id),
                LastSeenAt = seen.TryGetValue(c.Id, out var at) ? Utc(at) : null,
                Billing = billing[c.Id],
            }).ToList(),
            // What already stopped a clinic from working comes first, then the nearest end.
            Alerts = alerts.OrderBy(a => a.Kind switch { ClinicAlertKinds.Ended => 0, ClinicAlertKinds.Grace => 1, ClinicAlertKinds.EndingSoon => 2, _ => 3 })
                .ThenBy(a => a.Days).ToList(),
        };
    }

    /// <summary>Money received and appointments of the last twelve months, of one clinic or all of them.</summary>
    public async Task<SystemCharts> ChartsAsync(string? clinicId = null, CancellationToken ct = default)
    {
        var first = new DateTime(ClinicClock.Today.Year, ClinicClock.Today.Month, 1).AddMonths(-11);
        var from = ClinicClock.ToUtc(first);
        var to = ClinicClock.ToUtc(first.AddMonths(12));

        // By the hour: few enough rows to bring here, and fine enough to put each in its month in Egypt time.
        var money = await db.Payments.AsNoTracking()
            .Where(p => p.PaymentDate >= from && p.PaymentDate < to && (clinicId == null || p.ClinicId == clinicId))
            .GroupBy(p => new { p.PaymentDate.Date, p.PaymentDate.Hour })
            .Select(g => new { g.Key.Date, g.Key.Hour, Value = g.Sum(p => p.Amount) }).ToListAsync(ct);
        var appointments = await db.Appointments.AsNoTracking()
            .Where(a => a.AppointmentDate >= from && a.AppointmentDate < to && (clinicId == null || a.ClinicId == clinicId))
            .GroupBy(a => new { a.AppointmentDate.Date, a.AppointmentDate.Hour })
            .Select(g => new { g.Key.Date, g.Key.Hour, Value = g.Count() }).ToListAsync(ct);

        List<MonthValue> ByMonth(IEnumerable<(DateTime At, decimal Value)> rows)
        {
            var sums = rows.Select(r => (At: ClinicClock.ToLocal(r.At), r.Value)).GroupBy(r => new DateOnly(r.At.Year, r.At.Month, 1))
                .ToDictionary(g => g.Key, g => g.Sum(r => r.Value));
            return Enumerable.Range(0, 12).Select(i => DateOnly.FromDateTime(first).AddMonths(i))
                .Select(m => new MonthValue { Month = m, Value = sums.GetValueOrDefault(m) }).ToList();
        }

        return new SystemCharts
        {
            Money = ByMonth(money.Select(m => (m.Date.AddHours(m.Hour), m.Value))),
            Appointments = ByMonth(appointments.Select(a => (a.Date.AddHours(a.Hour), (decimal)a.Value))),
        };
    }

    /// <summary>One clinic from the inside; null when there is no such clinic.</summary>
    public async Task<ClinicInside?> InsideAsync(string clinicId, CancellationToken ct = default)
    {
        var clinic = await db.Clinics.AsNoTracking().FirstOrDefaultAsync(c => c.Id == clinicId, ct);
        if (clinic is null) return null;

        var now = DateTime.UtcNow;
        var (dayStart, dayEnd, monthStart) = Periods();
        var nextMonth = ClinicClock.ToUtc(new DateTime(ClinicClock.Today.Year, ClinicClock.Today.Month, 1).AddMonths(1));

        var today = await db.Appointments.AsNoTracking().Where(a => a.ClinicId == clinicId && a.AppointmentDate >= dayStart && a.AppointmentDate < dayEnd)
            .GroupBy(a => a.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
        var payments = db.Payments.AsNoTracking().Where(p => p.ClinicId == clinicId && p.PaymentDate < dayEnd);

        var users = await db.Users.AsNoTracking().Where(u => u.ClinicId == clinicId && u.Role != Patient)
            .Select(u => new
            {
                u.FirstName, u.LastName, u.Role, u.Email, u.IsActive, u.LastLoginAt,
                LastToken = db.RefreshTokens.Where(t => t.UserId == u.Id).Max(t => (DateTime?)t.CreatedAt),
            }).ToListAsync(ct);
        var team = users.Select(u => new ClinicPerson
        {
            Name = $"{u.FirstName} {u.LastName}".Trim(), Role = u.Role, Email = u.Email ?? "", IsActive = u.IsActive,
            LastSeenAt = Latest(u.LastLoginAt, u.LastToken) is { } at ? Utc(at) : null,
        }).OrderBy(p => Enum.TryParse<UserRole>(p.Role, out var role) ? (int)role : 99).ThenBy(p => p.Name, StringComparer.Ordinal).ToList();

        var inside = new ClinicInside
        {
            Today = today.OrderBy(t => t.Status).Select(t => new StatusCount { Status = t.Status.ToString(), Count = t.Count }).ToList(),
            AppointmentsThisMonth = await db.Appointments.CountAsync(a => a.ClinicId == clinicId && a.AppointmentDate >= monthStart && a.AppointmentDate < nextMonth, ct),
            MoneyToday = await payments.Where(p => p.PaymentDate >= dayStart).SumAsync(p => p.Amount, ct),
            MoneyThisMonth = await payments.Where(p => p.PaymentDate >= monthStart).SumAsync(p => p.Amount, ct),
            NewPatientsThisMonth = await db.Patients.CountAsync(p => p.ClinicId == clinicId && p.CreatedAt >= monthStart, ct),
            PatientAccounts = await db.Users.CountAsync(u => u.ClinicId == clinicId && u.Role == Patient, ct),
            LastSeenAt = (await LastSeenAsync(clinicId, ct)).TryGetValue(clinicId, out var seen) ? Utc(seen) : null,
            Kind = clinic.Kind,
            Billing = (await BillingAsync([clinic], now, ct))[clinicId],
            Team = team,
        };

        if (clinic.CreatedBy == DemoClinics.Marker)
        {
            inside.DemoPassword = DemoClinics.Password;
            var patients = await db.Users.AsNoTracking().Where(u => u.ClinicId == clinicId && u.Role == Patient).ToListAsync(ct);
            inside.DemoLogins = team.Concat(patients.Select(u => new ClinicPerson
            {
                Name = $"{u.FirstName} {u.LastName}".Trim(), Role = u.Role, Email = u.Email ?? "", IsActive = u.IsActive,
            })).ToList();
        }
        return inside;
    }

    /// <summary>Who did what, newest first, in every clinic or one of them.</summary>
    public async Task<ActivityLogPage> ActivityAsync(string? clinicId, ActivityLogFilter filter, CancellationToken ct = default)
    {
        var page = Math.Max(1, filter.Page);
        var size = Math.Clamp(filter.PageSize, 5, 100);

        var q = db.AuditLogs.AsNoTracking().Where(a => a.ClinicId != null && a.UserId != null);
        if (!string.IsNullOrEmpty(clinicId)) q = q.Where(a => a.ClinicId == clinicId);
        if (!string.IsNullOrEmpty(filter.EntityName)) q = q.Where(a => a.EntityName == filter.EntityName);
        if (!string.IsNullOrEmpty(filter.Action)) q = q.Where(a => a.Action == filter.Action);
        if (filter.From is { } from)
        {
            if (from.Kind == DateTimeKind.Local) from = from.ToUniversalTime();
            q = q.Where(a => a.CreatedAt >= from);
        }

        var total = await q.CountAsync(ct);
        var logs = await q.OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id).Skip((page - 1) * size).Take(size)
            .Select(a => new { a.Id, a.CreatedAt, a.UserId, a.ClinicId, a.Action, a.EntityName, a.OldValuesJson, a.NewValuesJson }).ToListAsync(ct);

        var userIds = logs.Select(l => l.UserId).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FirstName, u.LastName, u.Role }).ToDictionaryAsync(u => u.Id, ct);
        var clinicIds = logs.Select(l => l.ClinicId).Distinct().ToList();
        var clinics = await db.Clinics.IgnoreQueryFilters().AsNoTracking().Where(c => clinicIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Name, ct);

        return new ActivityLogPage
        {
            Page = page,
            PageSize = size,
            Total = total,
            Items = logs.Select(l =>
            {
                var user = users.GetValueOrDefault(l.UserId!);
                return new ActivityLogEntry
                {
                    Id = l.Id,
                    At = Utc(l.CreatedAt),
                    // A patient who did something themselves stays "a patient" here.
                    UserName = user is null || user.Role == Patient ? "" : $"{user.FirstName} {user.LastName}".Trim(),
                    UserRole = user?.Role,
                    Action = l.Action,
                    EntityName = l.EntityName,
                    ClinicId = l.ClinicId,
                    ClinicName = clinics.GetValueOrDefault(l.ClinicId!),
                    Changes = ActivityLogService.ParseChanges(l.OldValuesJson, l.NewValuesJson).Where(c => ShownFields.Contains(c.Field)).ToList(),
                };
            }).ToList(),
        };
    }

    private async Task<Dictionary<string, ClinicBilling>> BillingAsync(List<Clinic> clinics, DateTime now, CancellationToken ct)
    {
        var one = clinics.Count == 1 ? clinics[0].Id : null;
        var subs = (await db.Subscriptions.AsNoTracking().Where(s => one == null || s.ClinicId == one).ToListAsync(ct))
            .GroupBy(s => s.ClinicId).ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.EndDate).First());
        var paid = db.SubscriptionPayments.IgnoreQueryFilters().AsNoTracking()
            .Where(p => !p.IsDeleted && p.Status == SubscriptionPaymentStatus.Paid && (one == null || p.ClinicId == one));
        var lastPaid = (await paid.Where(p => !paid.Any(later => later.ClinicId == p.ClinicId && later.PaidAt > p.PaidAt))
                .Select(p => new { p.ClinicId, p.PaidAt, p.AmountCents, p.Months }).ToListAsync(ct))
            .GroupBy(p => p.ClinicId).ToDictionary(g => g.Key, g => g.First());

        return clinics.ToDictionary(c => c.Id, c =>
        {
            var sub = subs.GetValueOrDefault(c.Id);
            var last = lastPaid.GetValueOrDefault(c.Id);
            // The clinic's own status is what its sign-in is judged by.
            var status = Enum.TryParse<SubscriptionStatus>(c.SubscriptionStatus, out var s) ? s : sub?.Status;
            var plan = sub?.Plan.ToString() ?? c.SubscriptionPlan ?? "";
            return new ClinicBilling
            {
                State = !c.IsActive ? BillingStates.Stopped
                    : status is { } st && SubscriptionRules.HasEnded(st, sub?.EndDate, now) ? BillingStates.Unpaid
                    : status == SubscriptionStatus.Trial ? BillingStates.Trial
                    : status == SubscriptionStatus.PastDue ? BillingStates.Grace
                    : BillingStates.Paid,
                Plan = plan,
                EndsAt = sub?.EndDate is { } end ? Utc(end) : null,
                DaysLeft = SubscriptionRules.DaysLeft(sub?.EndDate, now),
                MonthlyPrice = prices.Value.PriceFor(plan, 1) ?? (last is null ? null : Math.Round(last.AmountCents / 100m / Math.Max(1, last.Months))),
                LastPaidAt = last?.PaidAt is { } at ? Utc(at) : null,
                LastPaidAmount = last?.AmountCents / 100m,
            };
        });
    }

    /// <summary>Per clinic, the last time its people did something, signed in or kept a page open.</summary>
    private async Task<Dictionary<string, DateTime>> LastSeenAsync(string? clinicId, CancellationToken ct)
    {
        var users = db.Users.AsNoTracking().Where(u => u.ClinicId != null && (clinicId == null || u.ClinicId == clinicId));
        var logins = await users.Where(u => u.LastLoginAt != null)
            .GroupBy(u => u.ClinicId!).Select(g => new { ClinicId = g.Key, At = g.Max(u => u.LastLoginAt!.Value) }).ToListAsync(ct);
        var sessions = await users.Join(db.RefreshTokens, u => u.Id, t => t.UserId, (u, t) => new { ClinicId = u.ClinicId!, t.CreatedAt })
            .GroupBy(x => x.ClinicId).Select(g => new { ClinicId = g.Key, At = g.Max(x => x.CreatedAt) }).ToListAsync(ct);
        // The site owner's own changes to a clinic are not the clinic being used.
        var actions = await users.Join(db.AuditLogs.AsNoTracking(), u => u.Id, a => a.UserId, (u, a) => new { ClinicId = u.ClinicId!, a.CreatedAt })
            .GroupBy(x => x.ClinicId).Select(g => new { ClinicId = g.Key, At = g.Max(x => x.CreatedAt) }).ToListAsync(ct);
        return logins.Concat(sessions).Concat(actions).GroupBy(x => x.ClinicId).ToDictionary(g => g.Key, g => g.Max(x => x.At));
    }

    private static (DateTime DayStart, DateTime DayEnd, DateTime MonthStart) Periods()
    {
        var today = ClinicClock.Today;
        return (ClinicClock.ToUtc(today), ClinicClock.ToUtc(today.AddDays(1)), ClinicClock.ToUtc(new DateTime(today.Year, today.Month, 1)));
    }

    private static DateTime? Latest(DateTime? a, DateTime? b) => a is null ? b : b is null ? a : a > b ? a : b;

    private static DateTime Utc(DateTime at) => DateTime.SpecifyKind(at, DateTimeKind.Utc);
}
