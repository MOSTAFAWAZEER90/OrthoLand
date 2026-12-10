using OrthoFlowAI.Application.Messaging;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Domain.Interfaces;

namespace OrthoFlowAI.Infrastructure.Services;

public class DashboardService : IDashboardService
{
    private readonly IUnitOfWork _unitOfWork;

    public DashboardService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<ApiResponse<DashboardStats>> GetStatsAsync(
        string clinicId, DateTime? startDate = null, DateTime? endDate = null)
    {
        var now = DateTime.UtcNow;
        // "Today", "this week" and "this month" are the clinic's (Cairo) days, not UTC ones.
        var today = ClinicClock.Today;
        var monthStart = ClinicClock.ToUtc(new DateTime(today.Year, today.Month, 1));
        var nextMonth = ClinicClock.ToUtc(new DateTime(today.Year, today.Month, 1).AddMonths(1));
        var weekStart = ClinicClock.ToUtc(today.AddDays(-(int)today.DayOfWeek));
        var weekEnd = ClinicClock.ToUtc(today.AddDays(7 - (int)today.DayOfWeek));
        var stats = new DashboardStats();

        var allPatients = await _unitOfWork.Patients.FindAsync(p => p.ClinicId == clinicId);
        stats.TotalPatients = allPatients.Count;
        stats.ActivePatients = allPatients.Count(p => p.Status == PatientStatus.Active);
        stats.NewPatientsThisMonth = allPatients.Count(p => p.CreatedAt >= monthStart);

        var allDoctors = await _unitOfWork.Doctors.FindAsync(d => d.ClinicId == clinicId);
        stats.TotalDoctors = allDoctors.Count;

        var todayStart = ClinicClock.ToUtc(today);
        var todayEnd = ClinicClock.ToUtc(today.AddDays(1));
        var todayAppointments = await _unitOfWork.Appointments.FindAsync(a =>
            a.ClinicId == clinicId &&
            a.AppointmentDate >= todayStart &&
            a.AppointmentDate < todayEnd &&
            a.Status != AppointmentStatus.Cancelled);
        stats.TodayAppointments = todayAppointments.Count;

        var weekAppointments = await _unitOfWork.Appointments.FindAsync(a =>
            a.ClinicId == clinicId &&
            a.AppointmentDate >= weekStart &&
            a.AppointmentDate < weekEnd &&
            a.Status != AppointmentStatus.Cancelled);
        stats.WeekAppointments = weekAppointments.Count;

        var monthAppointments = await _unitOfWork.Appointments.FindAsync(a =>
            a.ClinicId == clinicId &&
            a.AppointmentDate >= monthStart &&
            a.Status != AppointmentStatus.Cancelled);
        stats.MonthAppointments = monthAppointments.Count(a => a.AppointmentDate < nextMonth);
        stats.MissedAppointments = monthAppointments.Count(a =>
            a.AppointmentDate < nextMonth && a.Status == AppointmentStatus.NoShow);
        stats.UpcomingAppointments = await _unitOfWork.Appointments.Query().CountAsync(a =>
            a.ClinicId == clinicId && a.AppointmentDate >= now &&
            (a.Status == AppointmentStatus.Scheduled || a.Status == AppointmentStatus.Confirmed || a.Status == AppointmentStatus.Rescheduled));

        stats.CompletedTreatments = allPatients.Count(p => p.Status == PatientStatus.Completed);
        stats.TreatmentCompletionRate = allPatients.Count == 0 ? 0 : stats.CompletedTreatments / (double)allPatients.Count;
        var ratings = await _unitOfWork.Feedbacks.FindAsync(f => f.ClinicId == clinicId && f.Rating > 0);
        stats.PatientSatisfaction = ratings.Count == 0 ? null : ratings.Average(f => f.Rating);

        var payments = await _unitOfWork.Payments.FindAsync(p => p.ClinicId == clinicId);
        var start = startDate ?? new DateTime(now.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = endDate ?? now;

        stats.TotalRevenue = payments.Sum(p => p.Amount);
        stats.MonthRevenue = payments.Where(p => p.PaymentDate >= monthStart).Sum(p => p.Amount);

        var invoices = await _unitOfWork.Invoices.FindAsync(i => i.ClinicId == clinicId);
        stats.TotalInvoices = invoices.Count;
        stats.OverdueInvoices = invoices.Count(i =>
            i.Status == InvoiceStatus.Overdue ||
            (i.DueDate < now && i.Status != InvoiceStatus.Paid && i.Status != InvoiceStatus.Cancelled));
        stats.PendingPayments = invoices
            .Where(i => i.Status != InvoiceStatus.Paid && i.Status != InvoiceStatus.Cancelled)
            .Sum(i => i.RemainingAmount);

        var unreadNotifications = await _unitOfWork.Notifications.FindAsync(n =>
            n.ClinicId == clinicId && !n.IsRead);
        stats.PendingNotifications = unreadNotifications.Count;

        var activeEmergencies = await _unitOfWork.EmergencyRequests.FindAsync(e =>
            e.ClinicId == clinicId && e.Status != "Resolved");
        stats.ActiveEmergencies = activeEmergencies.Count;

        return ApiResponse<DashboardStats>.SuccessResponse(stats);
    }

    public async Task<ApiResponse<RevenueChart>> GetRevenueChartAsync(string clinicId, int months = 12)
    {
        var today = ClinicClock.Today;
        var chart = new RevenueChart();

        for (var i = months - 1; i >= 0; i--)
        {
            var month = new DateTime(today.Year, today.Month, 1).AddMonths(-i);
            var monthStart = ClinicClock.ToUtc(month);
            var monthEnd = ClinicClock.ToUtc(month.AddMonths(1));

            var payments = await _unitOfWork.Payments.FindAsync(p =>
                p.ClinicId == clinicId &&
                p.PaymentDate >= monthStart &&
                p.PaymentDate < monthEnd);

            chart.DataPoints.Add(new ChartPoint
            {
                Month = DateOnly.FromDateTime(month),
                Label = month.ToString("MMM yyyy", System.Globalization.CultureInfo.InvariantCulture),
                Value = payments.Sum(p => p.Amount)
            });
        }

        return ApiResponse<RevenueChart>.SuccessResponse(chart);
    }

    public async Task<ApiResponse<AppointmentChart>> GetAppointmentChartAsync(string clinicId, int months = 12)
    {
        var today = ClinicClock.Today;
        var chart = new AppointmentChart();

        for (var i = months - 1; i >= 0; i--)
        {
            var month = new DateTime(today.Year, today.Month, 1).AddMonths(-i);
            var monthStart = ClinicClock.ToUtc(month);
            var monthEnd = ClinicClock.ToUtc(month.AddMonths(1));

            var appointments = await _unitOfWork.Appointments.FindAsync(a =>
                a.ClinicId == clinicId &&
                a.AppointmentDate >= monthStart &&
                a.AppointmentDate < monthEnd &&
                a.Status != AppointmentStatus.Cancelled);

            chart.DataPoints.Add(new ChartPoint
            {
                Month = DateOnly.FromDateTime(month),
                Label = month.ToString("MMM yyyy", System.Globalization.CultureInfo.InvariantCulture),
                Value = appointments.Count
            });
        }

        return ApiResponse<AppointmentChart>.SuccessResponse(chart);
    }

    public async Task<ApiResponse<List<TopDoctor>>> GetTopDoctorsAsync(string clinicId, int count = 5)
    {
        var doctors = await _unitOfWork.Doctors.Query()
            .Where(d => d.ClinicId == clinicId && d.User != null)
            .Select(d => new { d.Id, d.User!.FirstName, d.User.LastName })
            .ToListAsync();
        var patients = (await _unitOfWork.Patients.Query()
            .Where(p => p.ClinicId == clinicId && p.AssignedDoctorId != null)
            .GroupBy(p => p.AssignedDoctorId!)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync()).ToDictionary(x => x.Key, x => x.Count);
        var visits = (await _unitOfWork.Appointments.Query()
            .Where(a => a.ClinicId == clinicId && a.Status == AppointmentStatus.Completed)
            .GroupBy(a => a.DoctorId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync()).ToDictionary(x => x.Key, x => x.Count);
        // An invoice without a doctor counts for the patient's own doctor.
        var payments = await _unitOfWork.Payments.Query()
            .Where(p => p.ClinicId == clinicId)
            .Select(p => new { p.Amount, DoctorId = p.Invoice.DoctorId ?? p.Patient.AssignedDoctorId })
            .ToListAsync();
        var ratings = (await _unitOfWork.Feedbacks.Query()
            .Where(f => f.ClinicId == clinicId && f.DoctorId != null && f.Rating > 0)
            .Select(f => new { DoctorId = f.DoctorId!, f.Rating })
            .ToListAsync()).ToLookup(f => f.DoctorId, f => f.Rating);

        var topDoctors = doctors
            .Select(d => new TopDoctor
            {
                DoctorId = d.Id,
                DoctorName = $"{d.FirstName} {d.LastName}".Trim(),
                PatientCount = patients.GetValueOrDefault(d.Id),
                AppointmentCount = visits.GetValueOrDefault(d.Id),
                Revenue = payments.Where(p => p.DoctorId == d.Id).Sum(p => p.Amount),
                Rating = ratings[d.Id].Any() ? ratings[d.Id].Average() : null
            })
            // A doctor only sees their own patients, so colleagues would show up as empty rows.
            .Where(d => d.PatientCount > 0 || d.AppointmentCount > 0 || d.Revenue > 0)
            .OrderByDescending(d => d.AppointmentCount)
            .ThenByDescending(d => d.PatientCount)
            .Take(count)
            .ToList();

        return ApiResponse<List<TopDoctor>>.SuccessResponse(topDoctors);
    }

    public async Task<ApiResponse<List<RecentActivity>>> GetRecentActivityAsync(string clinicId, int count = 20)
    {
        var logs = await _unitOfWork.AuditLogs.Query()
            .Where(a => a.ClinicId == clinicId)
            .OrderByDescending(a => a.CreatedAt)
            .Take(count)
            .Select(a => new RecentActivity
            {
                Action = a.Action,
                EntityName = a.EntityName,
                EntityId = a.EntityId,
                UserName = a.UserId,
                CreatedAt = a.CreatedAt
            })
            .ToListAsync();

        return ApiResponse<List<RecentActivity>>.SuccessResponse(logs);
    }
}
