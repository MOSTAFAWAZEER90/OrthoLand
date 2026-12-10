using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Domain.Interfaces;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class PatientsController : ControllerBase
{
    private readonly IPatientService _patientService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<PatientsController> _logger;
    private readonly IAuthService _authService;
    private readonly OrthoFlowAI.Infrastructure.Identity.ApplicationUserManager _users;
    private readonly OrthoFlowAI.Infrastructure.Services.ActivityLogService _activity;

    public PatientsController(IPatientService patientService, IUnitOfWork unitOfWork, ILogger<PatientsController> logger,
        IAuthService authService, OrthoFlowAI.Infrastructure.Identity.ApplicationUserManager users,
        OrthoFlowAI.Infrastructure.Services.ActivityLogService activity)
    {
        _activity = activity;
        _patientService = patientService;
        _unitOfWork = unitOfWork;
        _logger = logger;
        _authService = authService;
        _users = users;
    }

    private const string ClinicalRoles = "SuperAdmin,ClinicOwner,Doctor,Receptionist";

    private string CurrentClinicId => HttpContext.Items["ClinicId"]?.ToString() ?? string.Empty;

    /// <summary>The patient of this clinic (the tenant filter scopes the lookup).</summary>
    private async Task<Patient?> FindClinicPatientAsync(string id) =>
        (await _unitOfWork.Patients.FindAsync(p => p.Id == id && !p.IsDeleted)).FirstOrDefault();

    /// <summary>
    /// Whether the patient has a portal login, and its email. Only the clinic sees this.
    /// </summary>
    [HttpGet("{id}/portal-account")]
    [Authorize(Roles = ClinicalRoles)]
    public async Task<IActionResult> GetPortalAccount(string id)
    {
        var patient = await FindClinicPatientAsync(id);
        if (patient is null) return NotFound(ApiResponse.FailResponse("Patient not found"));

        var user = string.IsNullOrEmpty(patient.UserId) ? null : await _users.FindByIdAsync(patient.UserId);
        return Ok(ApiResponse<PortalAccountInfo>.SuccessResponse(new PortalAccountInfo
        {
            Exists = user is not null,
            Email = user?.Email,
            IsActive = user?.IsActive ?? false,
            LastLoginAt = user?.LastLoginAt
        }));
    }

    /// <summary>
    /// Gives the patient their own login. The patient then sees only their own file in the
    /// portal; the clinic keeps seeing it as before.
    /// </summary>
    [HttpPost("{id}/portal-account")]
    [Authorize(Roles = ClinicalRoles)]
    public async Task<IActionResult> CreatePortalAccount(string id, [FromBody] PortalAccountRequest request)
    {
        var patient = await FindClinicPatientAsync(id);
        if (patient is null) return NotFound(ApiResponse.FailResponse("Patient not found"));

        if (!string.IsNullOrEmpty(patient.UserId) && await _users.FindByIdAsync(patient.UserId) is { } existing)
        {
            if (existing.IsActive)
                return BadRequest(ApiResponse.FailResponse("This patient already has an account."));
            // A stopped account is turned back on with a new password.
            existing.IsActive = true;
            await _users.UpdateAsync(existing);
            return await SetPasswordAsync(existing, request.Password);
        }

        var email = (request.Email ?? patient.Email ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(email))
            return BadRequest(ApiResponse.FailResponse("An email is required for the patient's login."));

        var registered = await _authService.RegisterAsync(new OrthoFlowAI.Infrastructure.Services.RegisterRequest
        {
            Email = email,
            Password = request.Password,
            FirstName = patient.FirstName,
            LastName = patient.LastName,
            Phone = patient.Phone,
            Role = nameof(UserRole.Patient)
        }, CurrentClinicId);
        if (!registered.Success || registered.Data is null)
            return BadRequest(ApiResponse.FailResponse(registered.Errors.FirstOrDefault() ?? registered.Message));

        patient.UserId = registered.Data.User.Id;
        if (string.IsNullOrWhiteSpace(patient.Email)) patient.Email = email;
        _unitOfWork.Patients.Update(patient);
        await _unitOfWork.CommitAsync();

        _logger.LogInformation("Portal account created for patient {PatientId}", id);
        return Ok(ApiResponse.SuccessResponse("Patient account created"));
    }

    /// <summary>Sets a new password for the patient's login (e.g. the patient forgot it).</summary>
    [HttpPost("{id}/portal-account/password")]
    [Authorize(Roles = ClinicalRoles)]
    public async Task<IActionResult> ResetPortalPassword(string id, [FromBody] PortalAccountRequest request)
    {
        var patient = await FindClinicPatientAsync(id);
        var user = patient is null || string.IsNullOrEmpty(patient.UserId) ? null : await _users.FindByIdAsync(patient.UserId);
        if (user is null) return NotFound(ApiResponse.FailResponse("This patient has no account."));
        return await SetPasswordAsync(user, request.Password);
    }

    /// <summary>Stops the patient's login (their file stays).</summary>
    [HttpDelete("{id}/portal-account")]
    [Authorize(Roles = ClinicalRoles)]
    public async Task<IActionResult> DisablePortalAccount(string id)
    {
        var patient = await FindClinicPatientAsync(id);
        var user = patient is null || string.IsNullOrEmpty(patient.UserId) ? null : await _users.FindByIdAsync(patient.UserId);
        if (user is null) return NotFound(ApiResponse.FailResponse("This patient has no account."));

        await _authService.DeactivateUserAsync(user.Id);
        return Ok(ApiResponse.SuccessResponse("Patient account stopped"));
    }

    private async Task<IActionResult> SetPasswordAsync(OrthoFlowAI.Infrastructure.Identity.ApplicationIdentityUser user, string password)
    {
        var token = await _users.GeneratePasswordResetTokenAsync(user);
        var result = await _users.ResetPasswordAsync(user, token, password);
        if (!result.Succeeded)
            return BadRequest(ApiResponse.FailResponse("Password not accepted.", result.Errors.Select(e => e.Description).ToList()));
        await _users.SetLockoutEndDateAsync(user, null);
        await _authService.LogoutAsync(user.Id);
        return Ok(ApiResponse.SuccessResponse("Password changed"));
    }

    /// <summary>Deleted files, newest first: one deleted by mistake can be put back.</summary>
    [HttpGet("deleted")]
    [Authorize(Roles = "ClinicOwner")]
    public async Task<IActionResult> GetDeleted()
    {
        var clinicId = CurrentClinicId;
        var rows = await _unitOfWork.Patients.Query().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.ClinicId == clinicId && p.IsDeleted)
            .OrderByDescending(p => p.UpdatedAt).Take(200)
            .Select(p => new DeletedPatient { Id = p.Id, Name = p.FirstName + " " + p.LastName, Phone = p.Phone, DeletedAt = p.UpdatedAt })
            .ToListAsync();
        return Ok(ApiResponse<List<DeletedPatient>>.SuccessResponse(rows));
    }

    /// <summary>Puts a deleted file back with everything in it. Its cancelled appointments stay cancelled.</summary>
    [HttpPost("{id}/restore")]
    [Authorize(Roles = "ClinicOwner")]
    public async Task<IActionResult> Restore(string id)
    {
        var clinicId = CurrentClinicId;
        var patient = await _unitOfWork.Patients.Query().IgnoreQueryFilters()
            .FirstOrDefaultAsync(p => p.Id == id && p.ClinicId == clinicId && p.IsDeleted);
        if (patient is null) return NotFound(ApiResponse.FailResponse("Patient not found"));

        patient.IsDeleted = false;
        // The login stays stopped until the clinic turns it on; one whose email was given away starts afresh.
        if (!string.IsNullOrEmpty(patient.UserId)
            && (await _users.FindByIdAsync(patient.UserId))?.Email?.StartsWith(AuthService.FreedEmailPrefix, StringComparison.Ordinal) != false)
            patient.UserId = null;
        await _unitOfWork.CommitAsync();
        return Ok(ApiResponse.SuccessResponse("Patient restored"));
    }

    /// <summary>
    /// Get all patients with filtering and pagination
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<PagedResult<Patient>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAll([FromQuery] PatientFilterRequest filter)
    {
        _logger.LogInformation("Getting patients - Page: {PageNumber}, Size: {PageSize}, Status: {Status}",
            filter.PageNumber, filter.PageSize, filter.Status);

        var result = await _patientService.GetAllAsync(
            filter.PageNumber,
            filter.PageSize,
            filter.SearchTerm,
            filter.Status,
            filter.AssignedDoctorId,
            filter.BranchId,
            filter.TreatmentType);

        return Ok(result);
    }

    /// <summary>
    /// Get all patients with filtering and pagination (POST)
    /// </summary>
    [HttpPost("filter")]
    [ProducesResponseType(typeof(ApiResponse<PagedResult<Patient>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Filter([FromBody] PatientFilterRequest filter)
    {
        _logger.LogInformation("Filtering patients - Page: {PageNumber}, Size: {PageSize}", filter.PageNumber, filter.PageSize);

        var result = await _patientService.GetAllAsync(
            filter.PageNumber,
            filter.PageSize,
            filter.SearchTerm,
            filter.Status,
            filter.AssignedDoctorId,
            filter.BranchId,
            filter.TreatmentType);

        return Ok(result);
    }

    /// <summary>
    /// Get a patient by ID
    /// </summary>
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(ApiResponse<Patient>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(string id)
    {
        _logger.LogInformation("Getting patient: {PatientId}", id);
        var result = await _patientService.GetByIdAsync(id);

        if (!result.Success || result.Data is null)
        {
            return NotFound(result);
        }

        // Staff opening the file is part of the activity log (not the patient looking at their own).
        if (!User.IsInRole("Patient"))
            await _activity.RecordPatientViewAsync(result.Data.Id, result.Data.ClinicId);

        return Ok(result);
    }

    /// <summary>
    /// Get patient treatment profile with related data
    /// </summary>
    [HttpGet("{id}/profile")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetProfile(string id)
    {
        _logger.LogInformation("Getting patient profile: {PatientId}", id);
        var result = await _patientService.GetByIdAsync(id);

        if (!result.Success || result.Data == null)
        {
            return NotFound(result);
        }

        var patient = result.Data;
        var appointments = await _unitOfWork.Appointments.FindAsync(a => a.PatientId == id && !a.IsDeleted);
        var invoices = await _unitOfWork.Invoices.FindAsync(i => i.PatientId == id && !i.IsDeleted);
        var visits = await _unitOfWork.TreatmentVisits.FindAsync(v => v.PatientId == id && !v.IsDeleted);
        var photos = await _unitOfWork.Photos.FindAsync(p => p.PatientId == id && !p.IsDeleted);
        var documents = await _unitOfWork.Documents.FindAsync(d => d.PatientId == id && !d.IsDeleted);

        var profile = new
        {
            patient,
            stats = new
            {
                totalAppointments = appointments.Count(),
                completedAppointments = appointments.Count(a => a.Status == AppointmentStatus.Completed),
                upcomingAppointments = appointments.Count(a => a.AppointmentDate > DateTime.UtcNow && a.Status != AppointmentStatus.Cancelled),
                totalVisits = visits.Count(),
                totalInvoices = invoices.Count(),
                totalPhotos = photos.Count(),
                totalDocuments = documents.Count()
            }
        };

        return Ok(ApiResponse<object>.SuccessResponse(profile, "Patient profile retrieved"));
    }

    /// <summary>
    /// Get patient treatment timeline
    /// </summary>
    [HttpGet("{id}/timeline")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTimeline(string id)
    {
        _logger.LogInformation("Getting patient timeline: {PatientId}", id);
        var result = await _patientService.GetByIdAsync(id);

        if (!result.Success || result.Data == null)
        {
            return NotFound(result);
        }

        var visits = await _unitOfWork.TreatmentVisits.FindAsync(v => v.PatientId == id && !v.IsDeleted);
        var appointments = await _unitOfWork.Appointments.FindAsync(a => a.PatientId == id && !a.IsDeleted);

        var visitItems = visits
            .Select(v => new TimelineItem
            {
                Type = "visit",
                Date = v.VisitDate,
                Title = $"Visit - {v.VisitDate:d MMM yyyy}",
                DoctorNotes = v.DoctorNotes,
                WireChanged = v.WireChanged,
                BracketReplaced = v.BracketReplaced,
                RubberBandsUsed = v.RubberBandsUsed,
                PainLevel = v.PainLevel.ToString(),
                Medication = v.Medication
            });

        var appointmentItems = appointments
            .Select(a => new TimelineItem
            {
                Type = "appointment",
                Date = a.AppointmentDate,
                Title = $"{a.Type} - {a.AppointmentDate:d MMM yyyy HH:mm}",
                Notes = a.Notes,
                Status = a.Status.ToString(),
                AppointmentType = a.Type.ToString(),
                Duration = a.Duration
            });

        var timeline = visitItems
            .Concat(appointmentItems)
            .OrderByDescending(x => x.Date)
            .ToList();

        return Ok(ApiResponse<object>.SuccessResponse(timeline, "Patient timeline retrieved"));
    }

    /// <summary>
    /// Create a new patient
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<Patient>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreatePatientRequest request)
    {
        _logger.LogInformation("Creating patient: {FirstName} {LastName}", request.FirstName, request.LastName);

        var clinicId = HttpContext.Items["ClinicId"]?.ToString() ?? string.Empty;

        var patient = new Patient
        {
            FirstName = request.FirstName,
            LastName = request.LastName,
            Email = request.Email,
            Phone = request.Phone,
            DateOfBirth = request.DateOfBirth,
            Gender = request.Gender,
            Address = request.Address,
            City = request.City,
            EmergencyContactName = request.EmergencyContactName,
            EmergencyContactPhone = request.EmergencyContactPhone,
            InsuranceProvider = request.InsuranceProvider,
            InsuranceNumber = request.InsuranceNumber,
            Diagnosis = request.Diagnosis,
            TreatmentPlanDescription = request.TreatmentPlanDescription,
            TreatmentType = request.TreatmentType,
            TreatmentStartDate = request.TreatmentStartDate,
            EstimatedEndDate = request.EstimatedEndDate,
            AssignedDoctorId = request.AssignedDoctorId,
            BranchId = request.BranchId,
            Tags = request.Tags,
            TotalTreatmentCost = request.TotalTreatmentCost,
            Notes = request.Notes,
            ClinicId = clinicId,
            Status = PatientStatus.Active
        };

        patient.CreatedBy = User.FindFirstValue(ClaimTypes.NameIdentifier);

        var result = await _patientService.CreateAsync(patient);

        if (!result.Success)
        {
            return BadRequest(result);
        }

        _logger.LogInformation("Patient created: {Id}", result.Data!.Id);
        return CreatedAtAction(nameof(GetById), new { id = result.Data.Id }, result);
    }

    /// <summary>
    /// Update an existing patient
    /// </summary>
    [HttpPut("{id}")]
    [ProducesResponseType(typeof(ApiResponse<Patient>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Update(string id, [FromBody] UpdatePatientRequest request)
    {
        _logger.LogInformation("Updating patient: {PatientId}", id);

        var existing = await _patientService.GetByIdAsync(id);
        if (!existing.Success || existing.Data == null)
        {
            return NotFound(existing);
        }

        var patient = existing.Data;

        if (request.FirstName != null) patient.FirstName = request.FirstName;
        if (request.LastName != null) patient.LastName = request.LastName;
        if (request.Email != null) patient.Email = request.Email;
        if (request.Phone != null) patient.Phone = request.Phone;
        if (request.DateOfBirth.HasValue) patient.DateOfBirth = request.DateOfBirth;
        if (request.Gender.HasValue) patient.Gender = request.Gender;
        if (request.Address != null) patient.Address = request.Address;
        if (request.City != null) patient.City = request.City;
        if (request.EmergencyContactName != null) patient.EmergencyContactName = request.EmergencyContactName;
        if (request.EmergencyContactPhone != null) patient.EmergencyContactPhone = request.EmergencyContactPhone;
        if (request.InsuranceProvider != null) patient.InsuranceProvider = request.InsuranceProvider;
        if (request.InsuranceNumber != null) patient.InsuranceNumber = request.InsuranceNumber;
        if (request.Diagnosis != null) patient.Diagnosis = request.Diagnosis;
        if (request.TreatmentPlanDescription != null) patient.TreatmentPlanDescription = request.TreatmentPlanDescription;
        if (request.TreatmentType.HasValue) patient.TreatmentType = request.TreatmentType;
        if (request.TreatmentStartDate.HasValue) patient.TreatmentStartDate = request.TreatmentStartDate;
        if (request.EstimatedEndDate.HasValue) patient.EstimatedEndDate = request.EstimatedEndDate;
        if (request.Status.HasValue) patient.Status = request.Status.Value;
        if (request.AssignedDoctorId != null) patient.AssignedDoctorId = request.AssignedDoctorId;
        if (request.BranchId != null) patient.BranchId = request.BranchId;
        if (request.Tags != null) patient.Tags = request.Tags;
        if (request.TotalTreatmentCost.HasValue) patient.TotalTreatmentCost = request.TotalTreatmentCost.Value;
        if (request.Notes != null) patient.Notes = request.Notes;

        patient.UpdatedAt = DateTime.UtcNow;
        patient.UpdatedBy = User.FindFirstValue(ClaimTypes.NameIdentifier);

        var result = await _patientService.UpdateAsync(patient);

        if (!result.Success)
        {
            return BadRequest(result);
        }

        return Ok(result);
    }

    /// <summary>
    /// Delete a patient
    /// </summary>
    [HttpDelete("{id}")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [Authorize(Roles = ClinicalRoles)]
    public async Task<IActionResult> Delete(string id)
    {
        _logger.LogInformation("Deleting patient: {PatientId}", id);
        var portalUserId = (await FindClinicPatientAsync(id))?.UserId;
        var result = await _patientService.DeleteAsync(id);

        if (!result.Success)
        {
            return NotFound(result);
        }

        // A deleted patient's own login stops too.
        if (!string.IsNullOrEmpty(portalUserId)) await _authService.DeactivateUserAsync(portalUserId);

        return Ok(result);
    }
}

public class PortalAccountRequest
{
    public string? Email { get; set; }
    public string Password { get; set; } = string.Empty;
}

public class PortalAccountInfo
{
    public bool Exists { get; set; }
    public string? Email { get; set; }
    public bool IsActive { get; set; }
    public DateTime? LastLoginAt { get; set; }
}

public class TimelineItem
{
    public string Type { get; set; } = string.Empty;
    public DateTime Date { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? DoctorNotes { get; set; }
    public bool WireChanged { get; set; }
    public bool BracketReplaced { get; set; }
    public bool RubberBandsUsed { get; set; }
    public string? PainLevel { get; set; }
    public string? Medication { get; set; }
    public string? Notes { get; set; }
    public string? Status { get; set; }
    public string? AppointmentType { get; set; }
    public int Duration { get; set; }
}
