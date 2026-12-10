using System;
using System.ComponentModel.DataAnnotations;
using OrthoFlowAI.Domain.Enums;

namespace OrthoFlowAI.Application.DTOs;

public class InventoryDto
{
    [Required, MaxLength(200)]
    public string Name { get; set; } = string.Empty;
    public InventoryCategory Category { get; set; }
    public string? Brand { get; set; }
    public string? Model { get; set; }
    [Range(0, 1_000_000)]
    public int Quantity { get; set; }
    [Range(0, 1_000_000)]
    public int MinQuantity { get; set; }
    [Range(0, 100_000_000)]
    public decimal UnitPrice { get; set; }
    public string? SupplierName { get; set; }
    public string? SupplierPhone { get; set; }
    public string? BranchId { get; set; }
}

public class RestockRequest
{
    [Range(1, 100_000)]
    public int Quantity { get; set; }
}

public class BranchDto
{
    [Required, MaxLength(200)]
    public string Name { get; set; } = string.Empty;
    public string? Address { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public bool IsMainBranch { get; set; }
    public string? OperatingHours { get; set; }
}

public class StaffResponse
{
    public string Id { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public UserRole Role { get; set; }
    public string? Position { get; set; }
    public string? Department { get; set; }
    public StaffStatus Status { get; set; }
    public DateTime? HireDate { get; set; }
    public decimal? Salary { get; set; }
}

public class StaffDto
{
    /// <summary>Existing user to link. Leave empty to create a new account from the fields below.</summary>
    public string UserId { get; set; } = string.Empty;

    // New account (used when UserId is empty)
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    /// <summary>"Doctor", "Receptionist" or "Assistant".</summary>
    public string? Role { get; set; }
    public string? Password { get; set; }

    public string? Position { get; set; }
    public string? Department { get; set; }
    public StaffStatus Status { get; set; } = StaffStatus.Active;
    public DateTime? HireDate { get; set; }
    [Range(0, 100_000_000)]
    public decimal? Salary { get; set; }
}

public class StaffUpdateDto
{
    public string? Position { get; set; }
    public string? Department { get; set; }
    public StaffStatus? Status { get; set; }
    public DateTime? HireDate { get; set; }
    [Range(0, 100_000_000)]
    public decimal? Salary { get; set; }
}

public class AnalyticsResponse
{
    public int PatientCount { get; set; }
    public int AppointmentCount { get; set; }
    public int CompletedAppointments { get; set; }
    public int InvoiceCount { get; set; }
    public decimal TotalRevenue { get; set; }
    public int PhotoCount { get; set; }
    public int InventoryCount { get; set; }
    public int LowStockCount { get; set; }
    public int StaffCount { get; set; }
    public int BranchCount { get; set; }
    public int ActiveTreatmentCount { get; set; }
    public int CompletedTreatmentCount { get; set; }
    public decimal AverageJourneyScore { get; set; }
}
