using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Data;

namespace OrthoFlowAI.Api.Controllers;

/// <summary>
/// The clinic's side of the patient portal: read what a patient sent and answer. Patients could
/// write messages and emergencies, but nobody in the clinic had a screen that showed them.
/// </summary>
[ApiController]
[Route("api/patients/{patientId}/contact")]
[Authorize(Roles = "ClinicOwner,Doctor,Receptionist,Assistant")]
public class PatientContactController(ApplicationDbContext db) : ControllerBase
{
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;

    // The clinic and doctor filters apply: another clinic's (or another doctor's) patient is "not found".
    private Task<Patient?> FindPatientAsync(string id) => db.Patients.FirstOrDefaultAsync(p => p.Id == id);

    [HttpGet]
    public async Task<IActionResult> Get(string patientId)
    {
        var patient = await FindPatientAsync(patientId);
        if (patient is null) return NotFound(ApiResponse.FailResponse("Patient not found."));

        var messages = await db.ChatMessages.Where(m => m.PatientId == patientId)
            .OrderByDescending(m => m.CreatedAt).Take(200).ToListAsync();
        messages.Reverse();
        var senderIds = messages.Select(m => m.SenderId).Distinct().ToList();
        var names = await db.Users.AsNoTracking()
            .Where(u => senderIds.Contains(u.Id) && u.ClinicId == patient.ClinicId)
            .ToDictionaryAsync(u => u.Id, u => (u.FirstName + " " + u.LastName).Trim());

        var unread = messages.Where(m => m.SenderId == patient.UserId && !m.IsRead).ToList();
        foreach (var m in unread) { m.IsRead = true; m.ReadAt = DateTime.UtcNow; }
        if (unread.Count > 0) await db.SaveChangesAsync();

        var reports = await db.PainReports.AsNoTracking().Where(r => r.PatientId == patientId)
            .OrderByDescending(r => r.ReportDate).Take(50).ToListAsync();
        var emergencies = await db.EmergencyRequests.AsNoTracking().Where(e => e.PatientId == patientId)
            .OrderByDescending(e => e.CreatedAt).Take(50).ToListAsync();

        return Ok(ApiResponse<PatientContactResponse>.SuccessResponse(new PatientContactResponse
        {
            HasAccount = !string.IsNullOrEmpty(patient.UserId),
            Messages = messages.Select(m => new PatientContactMessage
            {
                Id = m.Id,
                FromPatient = m.SenderId == patient.UserId,
                SenderName = names.GetValueOrDefault(m.SenderId) ?? $"{patient.FirstName} {patient.LastName}".Trim(),
                Message = m.Message,
                CreatedAt = m.CreatedAt,
            }).ToList(),
            PainReports = reports.Select(r => new PortalPainReportResponse
            {
                Id = r.Id,
                ReportDate = r.ReportDate,
                PainLevel = r.PainLevel,
                HasBrokenWire = r.HasBrokenWire,
                HasLooseBracket = r.HasLooseBracket,
                HasBleeding = r.HasBleeding,
                HasSwelling = r.HasSwelling,
                Description = r.Description,
                IsEmergency = r.IsEmergency,
                DoctorNotified = r.DoctorNotified,
            }).ToList(),
            Emergencies = emergencies.Select(e => new PatientEmergency
            {
                Id = e.Id,
                Description = e.Description,
                Severity = e.Severity,
                Status = e.Status,
                CreatedAt = e.CreatedAt,
                ResolvedAt = e.ResolvedAt,
            }).ToList(),
        }));
    }

    [HttpPost("messages")]
    public async Task<IActionResult> Reply(string patientId, [FromBody] StaffMessageRequest request)
    {
        var patient = await FindPatientAsync(patientId);
        if (patient is null) return NotFound(ApiResponse.FailResponse("Patient not found."));
        if (string.IsNullOrWhiteSpace(request.Message))
            return BadRequest(ApiResponse.FailResponse("Message cannot be empty."));
        if (string.IsNullOrEmpty(patient.UserId))
            return BadRequest(ApiResponse.FailResponse("This patient has no portal account yet."));

        db.ChatMessages.Add(new ChatMessage
        {
            ClinicId = patient.ClinicId,
            PatientId = patient.Id,
            SenderId = UserId,
            ReceiverId = patient.UserId,
            Message = request.Message.Trim(),
            CreatedBy = UserId,
        });
        db.Notifications.Add(new Notification
        {
            ClinicId = patient.ClinicId,
            UserId = patient.UserId,
            Title = "رسالة جديدة من العيادة",
            Message = request.Message.Trim() is { Length: > 200 } text ? text[..200] + "…" : request.Message.Trim(),
            Type = NotificationType.General,
            Channel = NotificationChannel.InApp,
            CreatedBy = UserId,
        });
        await db.SaveChangesAsync();
        return Ok(ApiResponse.SuccessResponse("Message sent"));
    }

    [HttpPut("emergencies/{id}/resolve")]
    public async Task<IActionResult> Resolve(string patientId, string id)
    {
        var emergency = await db.EmergencyRequests.FirstOrDefaultAsync(e => e.Id == id && e.PatientId == patientId);
        if (emergency is null) return NotFound(ApiResponse.FailResponse("Emergency request not found."));

        emergency.Status = "Resolved";
        emergency.ResolvedAt = DateTime.UtcNow;
        emergency.UpdatedBy = UserId;
        await db.SaveChangesAsync();
        return Ok(ApiResponse.SuccessResponse("Emergency resolved"));
    }
}
