using System.Globalization;
using MudBlazor;
using OrthoFlowAI.Application.DTOs;

namespace OrthoFlowAI.Web.Components.Shared;

/// <summary>How activity log rows are worded: "Dr. Omar edited an appointment · Mona Ali".</summary>
public static class ActivityView
{
    public const string Created = "Created", Updated = "Updated", Deleted = "Deleted", Viewed = "Viewed", Restored = "Restored";

    /// <summary>Action → verb (English key of <see cref="Localization.Arabic.Texts"/>).</summary>
    public static readonly Dictionary<string, string> Verbs = new()
    {
        [Created] = "added",
        [Updated] = "edited",
        [Deleted] = "deleted",
        [Viewed] = "opened",
        [Restored] = "restored",
    };

    /// <summary>Record kind → noun (English key).</summary>
    public static readonly Dictionary<string, string> Things = new()
    {
        ["Patient"] = "a patient file",
        ["Appointment"] = "an appointment",
        ["TreatmentVisit"] = "a treatment visit",
        ["Invoice"] = "an invoice",
        ["Payment"] = "a payment",
        ["Installment"] = "an installment",
        ["Photo"] = "a photo",
        ["Document"] = "a document",
        ["Doctor"] = "a doctor",
        ["Staff"] = "a staff member",
        ["InventoryItem"] = "an inventory item",
        ["Referral"] = "a referral",
        ["Branch"] = "a branch",
        ["ClinicMessagingSettings"] = "the messaging settings",
        ["Clinic"] = "the clinic details",
        ["PainReport"] = "a pain report",
        ["EmergencyRequest"] = "an emergency request",
        ["PatientFileRequest"] = "a patient file request",
        ["PatientAiReview"] = "an AI case review",
    };

    /// <summary>Changed field → label (English key). Fields not listed are shown spaced out ("Wire Changed").</summary>
    public static readonly Dictionary<string, string> Fields = new()
    {
        ["Status"] = "Status",
        ["AppointmentDate"] = "Appointment time",
        ["EndTime"] = "End time",
        ["Duration"] = "Duration",
        ["Type"] = "Type",
        ["Notes"] = "Notes",
        ["DoctorId"] = "Doctor",
        ["AssignedDoctorId"] = "Doctor",
        ["BranchId"] = "Branch",
        ["FirstName"] = "First name",
        ["LastName"] = "Last name",
        ["Phone"] = "Phone",
        ["Email"] = "Email",
        ["Address"] = "Address",
        ["DateOfBirth"] = "Date of birth",
        ["Gender"] = "Gender",
        ["Diagnosis"] = "Diagnosis",
        ["TreatmentPlanDescription"] = "Treatment plan",
        ["TreatmentType"] = "Treatment type",
        ["TreatmentStartDate"] = "Treatment start",
        ["EstimatedEndDate"] = "Expected end",
        ["TotalTreatmentCost"] = "Treatment cost",
        ["AmountPaid"] = "Paid",
        ["PaidAmount"] = "Paid",
        ["AmountRemaining"] = "Remaining",
        ["RemainingAmount"] = "Remaining",
        ["TotalAmount"] = "Total",
        ["Discount"] = "Discount",
        ["Tax"] = "Tax",
        ["PaymentStatus"] = "Payment status",
        ["DueDate"] = "Due date",
        ["Amount"] = "Amount",
        ["PaymentMethod"] = "Payment method",
        ["PaymentDate"] = "Payment date",
        ["VisitDate"] = "Visit date",
        ["PainLevel"] = "Pain level",
        ["DoctorNotes"] = "Doctor's notes",
        ["Medication"] = "Medication",
        ["NextAppointmentDate"] = "Next appointment",
        ["Quantity"] = "Quantity",
        ["UnitPrice"] = "Unit price",
        ["Salary"] = "Salary",
        ["Position"] = "Position",
        ["ShareCode"] = "Code for patient file requests",
    };

    public static Color ActionColor(string action) => action switch
    {
        Created => Color.Success,
        Deleted => Color.Error,
        Updated => Color.Info,
        _ => Color.Default,
    };

    public static string ActionIcon(string action) => action switch
    {
        Created => Icons.Material.Filled.AddCircle,
        Deleted => Icons.Material.Filled.DeleteForever,
        Restored => Icons.Material.Filled.Restore,
        Updated => Icons.Material.Filled.Edit,
        _ => Icons.Material.Filled.Visibility,
    };

    /// <summary>A UTC time in clinic (Egypt) time. Times read from the API are already in clinic time.</summary>
    public static DateTime InCairo(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Services.ClinicTimeJsonConverter.ClinicZone);

    public static DateTime ClinicNow => InCairo(DateTime.UtcNow);

    /// <summary>A stored value (UTC) as text: dates in Egypt time; the caller translates codes and yes/no.</summary>
    public static string? AsDate(string? value) =>
        value is { Length: >= 10 } && value.Contains('T')
        && DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt)
            ? InCairo(dt).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)
            : null;

    /// <summary>Groups rows by day for the list headings.</summary>
    public static IEnumerable<IGrouping<DateTime, ActivityLogEntry>> ByDay(IEnumerable<ActivityLogEntry> items) =>
        items.GroupBy(i => i.At.Date); // At is already clinic time
}
