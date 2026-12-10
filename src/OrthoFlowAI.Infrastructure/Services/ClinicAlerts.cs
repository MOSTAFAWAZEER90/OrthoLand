using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Data;

namespace OrthoFlowAI.Infrastructure.Services;

/// <summary>
/// Puts a notification in front of the people who look after a patient: their doctor, the clinic's
/// owner and reception. Adds the rows; the caller saves.
/// </summary>
public class ClinicAlerts
{
    private readonly ApplicationDbContext _db;

    public ClinicAlerts(ApplicationDbContext db) => _db = db;

    public async Task<List<string>> AboutPatientAsync(Patient patient, string title, string message, NotificationType type)
    {
        var doctorUserId = patient.AssignedDoctorId is null ? null : await _db.Doctors.IgnoreQueryFilters()
            .Where(d => d.Id == patient.AssignedDoctorId && d.ClinicId == patient.ClinicId && !d.IsDeleted)
            .Select(d => d.UserId).FirstOrDefaultAsync();

        var people = await _db.Users.AsNoTracking()
            .Where(u => u.ClinicId == patient.ClinicId && u.IsActive
                        && (u.Id == doctorUserId || u.Role == nameof(UserRole.ClinicOwner) || u.Role == nameof(UserRole.Receptionist)))
            .Select(u => u.Id).ToListAsync();

        foreach (var userId in people)
        {
            _db.Notifications.Add(new Notification
            {
                ClinicId = patient.ClinicId,
                UserId = userId,
                Title = title,
                Message = message,
                Type = type,
                Channel = NotificationChannel.InApp,
                RelatedEntityType = nameof(Patient),
                RelatedEntityId = patient.Id,
            });
        }
        return people;
    }
}
