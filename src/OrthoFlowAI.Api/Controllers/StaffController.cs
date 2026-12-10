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
public class StaffController : ControllerBase
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<StaffController> _logger;
    private readonly IAuthService _authService;

    /// <summary>Salaries are between the owner and the employee.</summary>
    private bool CanSeeSalaries => User.IsInRole(nameof(UserRole.ClinicOwner)) || User.IsInRole(nameof(UserRole.SuperAdmin));

    private static readonly HashSet<string> StaffRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(UserRole.Doctor), nameof(UserRole.Receptionist), nameof(UserRole.Assistant),
    };

    public StaffController(IUnitOfWork unitOfWork, ILogger<StaffController> logger, IAuthService authService)
    {
        _unitOfWork = unitOfWork;
        _logger = logger;
        _authService = authService;
    }

    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<PagedResult<StaffResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAll([FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 50,
        [FromQuery] string? search = null, [FromQuery] StaffStatus? status = null)
    {
        var staff = await _unitOfWork.Staff.FindAsync(s =>
            (status == null || s.Status == status.Value) &&
            (string.IsNullOrEmpty(search) ||
             (s.User.FirstName + " " + s.User.LastName).Contains(search)),
            s => s.User);

        var showSalary = CanSeeSalaries;
        var items = staff.Select(s => new StaffResponse
        {
            Id = s.Id,
            UserId = s.UserId,
            FullName = $"{s.User.FirstName} {s.User.LastName}".Trim(),
            Role = s.User.Role,
            Position = s.Position,
            Department = s.Department,
            Status = s.Status,
            HireDate = s.HireDate,
            Salary = showSalary ? s.Salary : null
        }).ToList();

        // The owner and doctors who came without an employee record are part of the team too (nothing to edit: no Id).
        if (status is null or StaffStatus.Active)
        {
            var listed = (await _unitOfWork.Staff.FindAsync(s => true)).Select(s => s.UserId).ToList();
            var doctors = await _unitOfWork.Doctors.FindAsync(d => d.IsAcceptingPatients && !listed.Contains(d.UserId)
                && (string.IsNullOrEmpty(search) || (d.User.FirstName + " " + d.User.LastName).Contains(search)), d => d.User);
            items.AddRange(doctors.Where(d => d.User is not null).Select(d => new StaffResponse
            {
                UserId = d.UserId,
                FullName = $"{d.User.FirstName} {d.User.LastName}".Trim(),
                Role = d.User.Role,
                Position = d.Specialty,
                Status = StaffStatus.Active,
            }));
        }
        items = items.OrderBy(s => s.Role).ThenBy(s => s.FullName).ToList();

        return Ok(ApiResponse<PagedResult<StaffResponse>>.SuccessResponse(new PagedResult<StaffResponse>
        {
            Items = items,
            TotalCount = items.Count,
            PageNumber = pageNumber,
            PageSize = pageSize
        }));
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(string id)
    {
        var staff = (await _unitOfWork.Staff.FindAsync(s => s.Id == id, s => s.User)).FirstOrDefault();
        if (staff == null || staff.IsDeleted) return NotFound(ApiResponse.FailResponse("Staff not found"));

        return Ok(ApiResponse<StaffResponse>.SuccessResponse(new StaffResponse
        {
            Id = staff.Id,
            UserId = staff.UserId,
            FullName = $"{staff.User.FirstName} {staff.User.LastName}".Trim(),
            Role = staff.User.Role,
            Position = staff.Position,
            Department = staff.Department,
            Status = staff.Status,
            HireDate = staff.HireDate,
            Salary = CanSeeSalaries ? staff.Salary : null
        }));
    }

    [HttpPost]
    [Authorize(Roles = "SuperAdmin,ClinicOwner")] // managing the team is the owner's job
    [ProducesResponseType(typeof(ApiResponse<Staff>), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] StaffDto request)
    {
        var clinicId = HttpContext.Items["ClinicId"]?.ToString() ?? string.Empty;

        // The add-staff form had no way to give a name/email: create the employee's
        // login here when no existing user is linked.
        if (string.IsNullOrWhiteSpace(request.UserId))
        {
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.FirstName)
                || string.IsNullOrWhiteSpace(request.Password))
                return BadRequest(ApiResponse.FailResponse("Name, email and a temporary password are required."));

            var role = string.IsNullOrWhiteSpace(request.Role) ? nameof(UserRole.Receptionist) : request.Role;
            if (!StaffRoles.Contains(role))
                return BadRequest(ApiResponse.FailResponse("Role must be Doctor, Receptionist or Assistant."));

            var registered = await _authService.RegisterAsync(new OrthoFlowAI.Infrastructure.Services.RegisterRequest
            {
                Email = request.Email.Trim(),
                Password = request.Password,
                FirstName = request.FirstName.Trim(),
                LastName = request.LastName?.Trim() ?? string.Empty,
                Phone = request.Phone,
                Role = role,
            }, clinicId);
            if (!registered.Success || registered.Data is null)
                return BadRequest(ApiResponse.FailResponse(registered.Errors.FirstOrDefault() ?? registered.Message));

            request.UserId = registered.Data.User.Id;
        }

        // Verify the referenced user belongs to this clinic (the comment said so; the code didn't check).
        var users = await _unitOfWork.ApplicationUsers.FindAsync(u => u.Id == request.UserId);
        var linkedUser = users.FirstOrDefault();
        if (linkedUser == null || linkedUser.ClinicId != clinicId)
        {
            return BadRequest(ApiResponse.FailResponse("Linked user not found."));
        }

        var existing = await _unitOfWork.Staff.FindAsync(s => s.UserId == request.UserId);
        if (existing.Any())
        {
            return BadRequest(ApiResponse.FailResponse("This user is already linked as staff."));
        }

        var staff = new Staff
        {
            UserId = request.UserId,
            Position = request.Position,
            Department = request.Department,
            Status = request.Status,
            HireDate = request.HireDate,
            Salary = request.Salary,
            ClinicId = clinicId
        };
        staff.CreatedBy = User.FindFirstValue(ClaimTypes.NameIdentifier);

        await _unitOfWork.Staff.AddAsync(staff);
        // A doctor also needs a doctor's profile: appointments, patients and visits hang on it.
        if (linkedUser.Role == UserRole.Doctor && !await _unitOfWork.Doctors.AnyAsync(d => d.UserId == linkedUser.Id))
            await _unitOfWork.Doctors.AddAsync(new Doctor
            {
                ClinicId = clinicId, UserId = linkedUser.Id, Specialty = request.Position, IsAcceptingPatients = true, CreatedBy = staff.CreatedBy,
            });
        await _unitOfWork.CommitAsync();

        return CreatedAtAction(nameof(GetById), new { id = staff.Id }, ApiResponse<Staff>.SuccessResponse(staff, "Staff created"));
    }

    [HttpPut("{id}")]
    [Authorize(Roles = "SuperAdmin,ClinicOwner")] // managing the team is the owner's job
    public async Task<IActionResult> Update(string id, [FromBody] StaffUpdateDto request)
    {
        var staff = await _unitOfWork.Staff.GetByIdAsync(id);
        if (staff == null || staff.IsDeleted) return NotFound(ApiResponse.FailResponse("Staff not found"));

        if (request.Position != null) staff.Position = request.Position;
        if (request.Department != null) staff.Department = request.Department;
        if (request.Status.HasValue) staff.Status = request.Status.Value;
        if (request.HireDate.HasValue) staff.HireDate = request.HireDate;
        if (request.Salary.HasValue) staff.Salary = request.Salary;
        staff.UpdatedAt = DateTime.UtcNow;
        staff.UpdatedBy = User.FindFirstValue(ClaimTypes.NameIdentifier);

        _unitOfWork.Staff.Update(staff);
        if (request.Status.HasValue) await SetDoctorWorkingAsync(staff.UserId, request.Status.Value is StaffStatus.Active or StaffStatus.OnLeave);
        await _unitOfWork.CommitAsync();
        // Someone who left (or is suspended) must not keep a working login.
        if (request.Status.HasValue && staff.UserId != User.FindFirstValue(ClaimTypes.NameIdentifier))
            await _authService.SetUserActiveAsync(staff.UserId, request.Status.Value is StaffStatus.Active or StaffStatus.OnLeave);
        return Ok(ApiResponse.SuccessResponse("Staff updated"));
    }

    [HttpDelete("{id}")]
    [Authorize(Roles = "SuperAdmin,ClinicOwner")] // managing the team is the owner's job
    public async Task<IActionResult> Delete(string id)
    {
        var staff = await _unitOfWork.Staff.GetByIdAsync(id);
        if (staff == null || staff.IsDeleted) return NotFound(ApiResponse.FailResponse("Staff not found"));

        staff.IsDeleted = true;
        _unitOfWork.Staff.Update(staff);
        await SetDoctorWorkingAsync(staff.UserId, false);
        await _unitOfWork.CommitAsync();
        if (staff.UserId != User.FindFirstValue(ClaimTypes.NameIdentifier))
            await _authService.DeactivateUserAsync(staff.UserId);
        return Ok(ApiResponse.SuccessResponse("Staff removed"));
    }

    /// <summary>A doctor who left keeps their name on old visits, but no new patient or appointment can go to them.</summary>
    private async Task SetDoctorWorkingAsync(string userId, bool working)
    {
        foreach (var doctor in await _unitOfWork.Doctors.FindAsync(d => d.UserId == userId && d.IsAcceptingPatients != working))
        {
            doctor.IsAcceptingPatients = working;
            _unitOfWork.Doctors.Update(doctor);
        }
    }
}