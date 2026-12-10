using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Domain.Interfaces;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Identity;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Api.Controllers;

[ApiController]
[Route("api/super-admin/clinics")] // the web calls this path; [controller] produced "SuperAdminClinics"
[Authorize(Roles = "SuperAdmin")]
public class SuperAdminClinicsController : ControllerBase
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ApplicationDbContext _context;
    private readonly ILogger<SuperAdminClinicsController> _logger;

    public SuperAdminClinicsController(IUnitOfWork unitOfWork, ApplicationDbContext context, ILogger<SuperAdminClinicsController> logger)
    {
        _unitOfWork = unitOfWork;
        _context = context;
        _logger = logger;
    }

    /// <summary>
    /// Get all clinics with pagination and filtering (Super Admin only)
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<PagedResult<ClinicSummaryResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAll([FromQuery] SuperAdminClinicFilterRequest filter)
    {
        _logger.LogInformation("Super Admin getting all clinics - Page: {PageNumber}, Size: {PageSize}", filter.PageNumber, filter.PageSize);

        var query = _context.Clinics.Where(c => !c.IsDeleted).AsQueryable();

        if (!string.IsNullOrEmpty(filter.SearchTerm))
        {
            query = query.Where(c => c.Name.Contains(filter.SearchTerm) || (c.Email != null && c.Email.Contains(filter.SearchTerm)));
        }

        if (filter.IsActive.HasValue)
        {
            query = query.Where(c => c.IsActive == filter.IsActive.Value);
        }

        if (!string.IsNullOrEmpty(filter.SubscriptionPlan))
        {
            query = query.Where(c => c.SubscriptionPlan == filter.SubscriptionPlan);
        }

        if (!string.IsNullOrEmpty(filter.SubscriptionStatus))
        {
            query = query.Where(c => c.SubscriptionStatus == filter.SubscriptionStatus);
        }

        var total = await query.CountAsync();
        var items = await query
            .OrderByDescending(c => c.CreatedAt)
            .Skip((filter.PageNumber - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .Select(c => new ClinicSummaryResponse
            {
                Id = c.Id,
                Name = c.Name,
                Logo = c.Logo,
                Email = c.Email,
                Phone = c.Phone,
                City = c.City,
                Country = c.Country,
                SubscriptionPlan = c.SubscriptionPlan,
                SubscriptionStatus = c.SubscriptionStatus,
                IsActive = c.IsActive,
                Kind = c.Kind,
                CreatedAt = c.CreatedAt,
                TotalPatients = _context.Patients.Count(p => p.ClinicId == c.Id && !p.IsDeleted),
                TotalDoctors = _context.Doctors.Count(d => d.ClinicId == c.Id && !d.IsDeleted && d.IsAcceptingPatients),
                TotalBranches = _context.Branches.Count(b => b.ClinicId == c.Id && !b.IsDeleted),
                TotalAppointments = _context.Appointments.Count(a => a.ClinicId == c.Id && !a.IsDeleted),
                TotalRevenue = _context.Payments.Where(p => p.ClinicId == c.Id).Sum(p => p.Amount), // money received, part payments too
                SubscriptionEndDate = _context.Subscriptions.Where(x => x.ClinicId == c.Id && !x.IsDeleted).Max(x => x.EndDate)
            })
            .ToListAsync();

        var result = new PagedResult<ClinicSummaryResponse>
        {
            Items = items,
            TotalCount = total,
            PageNumber = filter.PageNumber,
            PageSize = filter.PageSize
        };

        return Ok(ApiResponse<PagedResult<ClinicSummaryResponse>>.SuccessResponse(result, "Clinics retrieved"));
    }

    /// <summary>
    /// Get a clinic by ID (Super Admin only)
    /// </summary>
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(ApiResponse<ClinicDetailResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(string id)
    {
        _logger.LogInformation("Super Admin getting clinic: {ClinicId}", id);

        var clinic = await _context.Clinics.FirstOrDefaultAsync(c => c.Id == id && !c.IsDeleted);
        if (clinic == null)
        {
            return NotFound(ApiResponse.FailResponse("Clinic not found"));
        }

        var response = new ClinicDetailResponse
        {
            Id = clinic.Id,
            Name = clinic.Name,
            Logo = clinic.Logo,
            Phone = clinic.Phone,
            Email = clinic.Email,
            Address = clinic.Address,
            City = clinic.City,
            Country = clinic.Country,
            Website = clinic.Website,
            BusinessHours = clinic.BusinessHours,
            WorkingDays = clinic.WorkingDays,
            PrimaryColor = clinic.PrimaryColor,
            SecondaryColor = clinic.SecondaryColor,
            SubscriptionPlan = clinic.SubscriptionPlan,
            SubscriptionStatus = clinic.SubscriptionStatus,
            Language = clinic.Language,
            IsActive = clinic.IsActive,
            CreatedAt = clinic.CreatedAt,
            Stats = new ClinicStats
            {
                TotalPatients = await _context.Patients.CountAsync(p => p.ClinicId == clinic.Id && !p.IsDeleted),
                TotalDoctors = await _context.Doctors.CountAsync(d => d.ClinicId == clinic.Id && !d.IsDeleted && d.IsAcceptingPatients),
                TotalStaff = await _context.Staff.CountAsync(s => s.ClinicId == clinic.Id && !s.IsDeleted),
                TotalBranches = await _context.Branches.CountAsync(b => b.ClinicId == clinic.Id && !b.IsDeleted),
                TotalAppointments = await _context.Appointments.CountAsync(a => a.ClinicId == clinic.Id && !a.IsDeleted),
                TotalInvoices = await _context.Invoices.CountAsync(i => i.ClinicId == clinic.Id && !i.IsDeleted),
                TotalRevenue = await _context.Payments.Where(p => p.ClinicId == clinic.Id).SumAsync(p => p.Amount),
                OutstandingBalance = await _context.Invoices.Where(i => i.ClinicId == clinic.Id && !i.IsDeleted && (i.PaymentStatus == PaymentStatus.Pending || i.PaymentStatus == PaymentStatus.Partial || i.PaymentStatus == PaymentStatus.Overdue)).SumAsync(i => i.TotalAmount - i.PaidAmount),
                ActiveSubscriptions = await _context.Subscriptions.CountAsync(s => s.ClinicId == clinic.Id && s.Status == SubscriptionStatus.Active)
            }
        };

        return Ok(ApiResponse<ClinicDetailResponse>.SuccessResponse(response, "Clinic retrieved"));
    }

    /// <summary>
    /// Create a new clinic (Super Admin only)
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<Clinic>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreateClinicRequest request)
    {
        _logger.LogInformation("Super Admin creating clinic: {Name}", request.Name);

        var clinic = new Clinic
        {
            Name = request.Name,
            Logo = request.Logo,
            Phone = request.Phone,
            Email = request.Email,
            Address = request.Address,
            City = request.City,
            Country = request.Country,
            Website = request.Website,
            BusinessHours = request.BusinessHours,
            WorkingDays = request.WorkingDays,
            PrimaryColor = request.PrimaryColor ?? "#0e7490",
            SecondaryColor = request.SecondaryColor ?? "#14b8a6",
            SubscriptionPlan = request.SubscriptionPlan ?? "Starter",
            SubscriptionStatus = request.SubscriptionStatus ?? "Trial",
            Language = request.Language ?? "English",
            IsActive = true
        };

        await _unitOfWork.Clinics.AddAsync(clinic);
        await _unitOfWork.CommitAsync();

        // Create default subscription
        var planEnum = Enum.TryParse<SubscriptionPlan>(clinic.SubscriptionPlan, out var sp) ? sp : SubscriptionPlan.Starter;
        var statusEnum = Enum.TryParse<SubscriptionStatus>(clinic.SubscriptionStatus, out var ss) ? ss : SubscriptionStatus.Trial;

        var limits = SubscriptionRules.LimitsOf(planEnum);
        var subscription = new Subscription
        {
            ClinicId = clinic.Id,
            Plan = planEnum,
            Status = statusEnum,
            BillingPeriod = BillingPeriod.Monthly,
            Amount = planEnum switch
            {
                SubscriptionPlan.Professional => 299,
                SubscriptionPlan.Enterprise => 999,
                _ => 99
            },
            StartDate = DateTime.UtcNow,
            EndDate = DateTime.UtcNow.AddDays(30),
            MaxPatients = limits.Patients,
            MaxStaff = limits.Staff,
            MaxBranches = limits.Branches,
            FeaturesJson = System.Text.Json.JsonSerializer.Serialize(GetPlanFeatures(clinic.SubscriptionPlan ?? "Starter"))
        };
        subscription.CreatedBy = "super-admin";
        await _unitOfWork.Subscriptions.AddAsync(subscription);
        await _unitOfWork.CommitAsync();

        _logger.LogInformation("Clinic created: {Id}", clinic.Id);
        return CreatedAtAction(nameof(GetById), new { id = clinic.Id }, ApiResponse<Clinic>.SuccessResponse(clinic, "Clinic created"));
    }

    /// <summary>
    /// Update a clinic (Super Admin only)
    /// </summary>
    [HttpPut("{id}")]
    [ProducesResponseType(typeof(ApiResponse<Clinic>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Update(string id, [FromBody] UpdateClinicRequest request)
    {
        _logger.LogInformation("Super Admin updating clinic: {ClinicId}", id);

        var clinic = await _unitOfWork.Clinics.GetByIdAsync(id);
        if (clinic == null || clinic.IsDeleted)
        {
            return NotFound(ApiResponse.FailResponse("Clinic not found"));
        }

        if (request.Name != null) clinic.Name = request.Name;
        if (request.Logo != null) clinic.Logo = request.Logo;
        if (request.Phone != null) clinic.Phone = request.Phone;
        if (request.Email != null) clinic.Email = request.Email;
        if (request.Address != null) clinic.Address = request.Address;
        if (request.City != null) clinic.City = request.City;
        if (request.Country != null) clinic.Country = request.Country;
        if (request.Website != null) clinic.Website = request.Website;
        if (request.BusinessHours != null) clinic.BusinessHours = request.BusinessHours;
        if (request.WorkingDays != null) clinic.WorkingDays = request.WorkingDays;
        if (request.PrimaryColor != null) clinic.PrimaryColor = request.PrimaryColor;
        if (request.SecondaryColor != null) clinic.SecondaryColor = request.SecondaryColor;
        if (request.SubscriptionPlan != null && Enum.TryParse<SubscriptionPlan>(request.SubscriptionPlan, out var newPlan) && Enum.IsDefined(newPlan))
        {
            clinic.SubscriptionPlan = newPlan.ToString();
            // The price and the limits are read from the subscription.
            if ((await _unitOfWork.Subscriptions.FindAsync(x => x.ClinicId == clinic.Id && !x.IsDeleted)).OrderByDescending(x => x.EndDate).FirstOrDefault() is { } plan
                && plan.Plan != newPlan)
            {
                plan.Plan = newPlan;
                (plan.MaxPatients, plan.MaxStaff, plan.MaxBranches) = SubscriptionRules.LimitsOf(newPlan);
                _unitOfWork.Subscriptions.Update(plan);
            }
        }
        if (request.SubscriptionStatus != null)
        {
            clinic.SubscriptionStatus = request.SubscriptionStatus;
            // Logins check the subscription's end date: turning a clinic back to Active or
            // Trial renews it for a month (so an expired trial really reopens).
            if (Enum.TryParse<SubscriptionStatus>(request.SubscriptionStatus, out var newStatus))
            {
                var current = (await _unitOfWork.Subscriptions.FindAsync(x => x.ClinicId == clinic.Id && !x.IsDeleted))
                    .OrderByDescending(x => x.EndDate).FirstOrDefault();
                if (current != null)
                {
                    current.Status = newStatus;
                    if (newStatus is SubscriptionStatus.Active or SubscriptionStatus.Trial
                        && (current.EndDate is null || current.EndDate < DateTime.UtcNow.AddDays(1)))
                        current.EndDate = DateTime.UtcNow.AddDays(30);
                    _unitOfWork.Subscriptions.Update(current);
                }
            }
        }
        if (request.Language != null) clinic.Language = request.Language;
        if (request.IsActive.HasValue) clinic.IsActive = request.IsActive.Value;

        clinic.UpdatedAt = DateTime.UtcNow;
        clinic.UpdatedBy = "super-admin";

        _unitOfWork.Clinics.Update(clinic);
        await _unitOfWork.CommitAsync();

        return Ok(ApiResponse<Clinic>.SuccessResponse(clinic, "Clinic updated"));
    }

    /// <summary>
    /// The clinic paid: adds months to its subscription (on top of what is left) and makes it Active.
    /// </summary>
    [HttpPost("{id}/renew")]
    [ProducesResponseType(typeof(ApiResponse<DateTime>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Renew(string id, [FromBody] RenewSubscriptionRequest request)
    {
        if (request.Months is < 1 or > 24)
            return BadRequest(ApiResponse.FailResponse("Months must be between 1 and 24."));

        var clinic = await _context.Clinics.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Id == id && !c.IsDeleted);
        if (clinic is null)
            return NotFound(ApiResponse.FailResponse("Clinic not found"));
        if (request.Amount is <= 0 or > 1_000_000)
            return BadRequest(ApiResponse.FailResponse("Enter the amount that was paid."));
        if (request.Amount is not null && !PaidWithWays.All.Contains(request.PaidWith))
            return BadRequest(ApiResponse.FailResponse("Choose how the clinic paid."));

        var now = DateTime.UtcNow;
        var end = await SubscriptionRenewal.RenewAsync(_context, clinic, request.Months, now, "super-admin", request.Amount);
        clinic.IsActive = true; // stopped for not paying, and now paid
        if (request.Amount is { } amount)
            _context.SubscriptionPayments.Add(new SubscriptionPayment
            {
                ClinicId = id, Plan = await SubscriptionRenewal.PlanOfAsync(_context, clinic), Months = request.Months,
                AmountCents = (long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero), Status = SubscriptionPaymentStatus.Paid,
                Provider = "Manual", PaidWith = request.PaidWith, PaidAt = now, NewEndDate = end, CreatedAt = now,
                RequestedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier),
            });
        await _context.SaveChangesAsync();

        _logger.LogInformation("Clinic {ClinicId} renewed for {Months} month(s) until {End}", id, request.Months, end);
        return Ok(ApiResponse<DateTime>.SuccessResponse(end, "Subscription renewed"));
    }

    /// <summary>The clinic is late with its payment: lets it keep working for some more days.</summary>
    [HttpPost("{id}/grace")]
    [ProducesResponseType(typeof(ApiResponse<DateTime>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Grace(string id, [FromBody] GraceRequest request)
    {
        if (request.Days is < 1 or > 60)
            return BadRequest(ApiResponse.FailResponse("Days must be between 1 and 60."));

        var clinic = await _context.Clinics.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Id == id && !c.IsDeleted);
        if (clinic is null || await SubscriptionRenewal.GiveDaysAsync(_context, clinic, request.Days, DateTime.UtcNow, "super-admin") is not { } end)
            return NotFound(ApiResponse.FailResponse("Clinic not found"));
        await _context.SaveChangesAsync();

        _logger.LogInformation("Clinic {ClinicId} got {Days} more days to pay, until {End}", id, request.Days, end);
        return Ok(ApiResponse<DateTime>.SuccessResponse(end, "Days added"));
    }

    /// <summary>
    /// Activate/Deactivate a clinic (Super Admin only). The wanted state is in the address: "switch it" sent
    /// twice in a few seconds looks like a double click and was answered without doing anything.
    /// </summary>
    [HttpPost("{id}/toggle-status")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ToggleStatus(string id, [FromQuery] bool? active = null)
    {
        _logger.LogInformation("Super Admin toggling clinic status: {ClinicId}", id);

        var clinic = await _unitOfWork.Clinics.GetByIdAsync(id);
        if (clinic == null || clinic.IsDeleted)
        {
            return NotFound(ApiResponse.FailResponse("Clinic not found"));
        }

        clinic.IsActive = active ?? !clinic.IsActive;
        clinic.UpdatedAt = DateTime.UtcNow;
        clinic.UpdatedBy = "super-admin";

        _unitOfWork.Clinics.Update(clinic);
        await _unitOfWork.CommitAsync();

        return Ok(ApiResponse.SuccessResponse($"Clinic {(clinic.IsActive ? "activated" : "deactivated")}"));
    }

    /// <summary>
    /// Get all clinics with pagination and filtering (POST for complex filters)
    /// </summary>
    [HttpPost("filter")]
    [ProducesResponseType(typeof(ApiResponse<PagedResult<ClinicSummaryResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Filter([FromBody] SuperAdminClinicFilterRequest filter)
    {
        return await GetAll(filter);
    }

    /// <summary>
    /// Get global system statistics (Super Admin only)
    /// </summary>
    [HttpGet("stats")]
    [ProducesResponseType(typeof(ApiResponse<SuperAdminStatsResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStats([FromServices] IOptions<SeedOptions> seed, [FromServices] UserManager<ApplicationIdentityUser> users)
    {
        _logger.LogInformation("Super Admin getting global stats");

        var stats = new SuperAdminStatsResponse
        {
            TotalClinics = await _context.Clinics.CountAsync(c => !c.IsDeleted),
            ActiveClinics = await _context.Clinics.CountAsync(c => !c.IsDeleted && c.IsActive),
            TotalPatients = await _context.Patients.CountAsync(p => !p.IsDeleted),
            TotalDoctors = await _context.Doctors.CountAsync(d => !d.IsDeleted && d.IsAcceptingPatients),
            TotalAppointments = await _context.Appointments.CountAsync(a => !a.IsDeleted),
            TotalRevenue = await _context.Payments.SumAsync(p => p.Amount),
            MonthlyRevenue = await _context.Payments
                .Where(p => p.PaymentDate >= DateTime.UtcNow.AddMonths(-1))
                .SumAsync(p => p.Amount),
            SubscriptionsByPlan = await _context.Subscriptions
                .Where(s => !s.IsDeleted)
                .GroupBy(s => s.Plan)
                .Select(g => new SubscriptionPlanStat { Plan = g.Key.ToString(), Count = g.Count() })
                .ToListAsync(),
            TopClinicsByRevenue = await _context.Clinics
                .Where(c => !c.IsDeleted)
                .Select(c => new ClinicRevenueStat
                {
                    ClinicId = c.Id,
                    ClinicName = c.Name,
                    Revenue = _context.Payments.Where(p => p.ClinicId == c.Id).Sum(p => p.Amount),
                    PatientCount = _context.Patients.Count(p => p.ClinicId == c.Id && !p.IsDeleted)
                })
                .OrderByDescending(x => x.Revenue)
                .Take(10)
                .ToListAsync(),
            PublicPassword = KnownPasswords.IsPublic(seed.Value.SuperAdminPassword)
                && await users.GetUserAsync(User) is { } me
                && KnownPasswords.OpensTrialAdmin(seed.Value, me, seed.Value.SuperAdminPassword)
                && await users.CheckPasswordAsync(me, seed.Value.SuperAdminPassword!)
        };

        return Ok(ApiResponse<SuperAdminStatsResponse>.SuccessResponse(stats, "Global stats retrieved"));
    }

    /// <summary>Which demo clinics are there now, and their logins.</summary>
    [HttpGet("demo")]
    public async Task<IActionResult> DemoStatus([FromServices] DemoClinics demo) =>
        Ok(ApiResponse<DemoClinicsStatus>.SuccessResponse(await demo.StatusAsync()));

    /// <summary>Adds a few made-up clinics with patients to try the site on.</summary>
    [HttpPost("demo")]
    public async Task<IActionResult> AddDemo([FromServices] DemoClinics demo)
    {
        var added = await demo.AddAsync();
        if (added is null)
            return BadRequest(ApiResponse.FailResponse("The demo clinics are already there. Remove them first to start over."));
        _logger.LogInformation("Super Admin added {Clinics} demo clinics", added.Clinics);
        return Ok(ApiResponse<DemoClinicsStatus>.SuccessResponse(added));
    }

    /// <summary>Deletes the demo clinics and everything in them. Real clinics are never touched.</summary>
    [HttpDelete("demo")]
    public async Task<IActionResult> RemoveDemo([FromServices] DemoClinics demo)
    {
        var removed = await demo.RemoveAsync();
        _logger.LogInformation("Super Admin removed {Clinics} demo clinics", removed);
        return Ok(ApiResponse<int>.SuccessResponse(removed));
    }

    private static List<string> GetPlanFeatures(string plan) => plan switch
    {
        "Starter" => new List<string> { "Up to 300 patients", "Appointment reminders", "Basic photo management", "2 users", "1 branch" },
        "Professional" => new List<string> { "Unlimited patients", "WhatsApp integration", "AI Reports", "10 users", "5 branches", "Advanced analytics", "Inventory management" },
        "Enterprise" => new List<string> { "Unlimited everything", "Custom branding", "API access", "Dedicated support", "Custom integrations", "White-label mobile app" },
        _ => new List<string> { "Basic features" }
    };
}

public class SuperAdminClinicFilterRequest
{
    public int PageNumber { get; set; } = 1;
    public int PageSize { get; set; } = 20;
    public string? SearchTerm { get; set; }
    public bool? IsActive { get; set; }
    public string? SubscriptionPlan { get; set; }
    public string? SubscriptionStatus { get; set; }
}

public class ClinicSummaryResponse
{
    public string Id { get; set; } = string.Empty;
    /// <summary>See <see cref="ClinicKinds"/>.</summary>
    public string? Kind { get; set; }
    public DateTime? SubscriptionEndDate { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Logo { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public string? SubscriptionPlan { get; set; }
    public string? SubscriptionStatus { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
    public int TotalPatients { get; set; }
    public int TotalDoctors { get; set; }
    public int TotalBranches { get; set; }
    public int TotalAppointments { get; set; }
    public decimal TotalRevenue { get; set; }
}

public class ClinicDetailResponse
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Logo { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public string? Website { get; set; }
    public string? BusinessHours { get; set; }
    public string? WorkingDays { get; set; }
    public string? PrimaryColor { get; set; }
    public string? SecondaryColor { get; set; }
    public string? SubscriptionPlan { get; set; }
    public string? SubscriptionStatus { get; set; }
    public string Language { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
    public ClinicStats Stats { get; set; } = new();
}

public class ClinicStats
{
    public int TotalPatients { get; set; }
    public int TotalDoctors { get; set; }
    public int TotalStaff { get; set; }
    public int TotalBranches { get; set; }
    public int TotalAppointments { get; set; }
    public int TotalInvoices { get; set; }
    public decimal TotalRevenue { get; set; }
    public decimal OutstandingBalance { get; set; }
    public int ActiveSubscriptions { get; set; }
}

public class SuperAdminStatsResponse
{
    public int TotalClinics { get; set; }
    public int ActiveClinics { get; set; }
    public int TotalPatients { get; set; }
    public int TotalDoctors { get; set; }
    public int TotalAppointments { get; set; }
    public decimal TotalRevenue { get; set; }
    public decimal MonthlyRevenue { get; set; }
    public List<SubscriptionPlanStat> SubscriptionsByPlan { get; set; } = new();
    public List<ClinicRevenueStat> TopClinicsByRevenue { get; set; } = new();
    /// <summary>The super admin asking still uses a password anyone can know.</summary>
    public bool PublicPassword { get; set; }
}

public class SubscriptionPlanStat
{
    public string Plan { get; set; } = string.Empty;
    public int Count { get; set; }
}

public class ClinicRevenueStat
{
    public string ClinicId { get; set; } = string.Empty;
    public string ClinicName { get; set; } = string.Empty;
    public decimal Revenue { get; set; }
    public int PatientCount { get; set; }
}

public class CreateClinicRequest
{
    public string Name { get; set; } = string.Empty;
    public string? Logo { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public string? Website { get; set; }
    public string? BusinessHours { get; set; }
    public string? WorkingDays { get; set; }
    public string? PrimaryColor { get; set; }
    public string? SecondaryColor { get; set; }
    public string? SubscriptionPlan { get; set; }
    public string? SubscriptionStatus { get; set; }
    public string? Language { get; set; }
}

public class UpdateClinicRequest
{
    public string? Name { get; set; }
    public string? Logo { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public string? Website { get; set; }
    public string? BusinessHours { get; set; }
    public string? WorkingDays { get; set; }
    public string? PrimaryColor { get; set; }
    public string? SecondaryColor { get; set; }
    public string? SubscriptionPlan { get; set; }
    public string? SubscriptionStatus { get; set; }
    public string? Language { get; set; }
    public bool? IsActive { get; set; }
}