using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;

namespace OrthoFlowAI.Infrastructure.Services;

/// <summary>
/// Turns a patient's file into a short clinical case for the AI. It never includes who the patient is:
/// no name, phone, email, address, insurance, money or ids; the patient's name is also blanked out
/// of the doctor's free-text notes. Ages instead of birth dates.
/// </summary>
public static class PatientCaseSummary
{
    public const int MaxVisits = 15;
    public const int MaxPainReports = 10;
    private const int MaxNoteLength = 400;

    public static string Build(Patient patient, IEnumerable<TreatmentVisit> visits, IEnumerable<PainReport> painReports,
        IEnumerable<Appointment> appointments, DateTime now)
    {
        var sb = new StringBuilder();
        var names = new[] { patient.FirstName, patient.LastName }.Where(n => n?.Trim().Length >= 2).Select(n => n.Trim()).ToArray();
        string Clean(string? text) => Scrub(text, names);

        sb.AppendLine("PATIENT");
        if (patient.DateOfBirth is { } dob) sb.AppendLine($"- Age: {AgeInYears(dob, now)} years");
        if (patient.Gender is { } gender) sb.AppendLine($"- Sex: {gender}");
        sb.AppendLine($"- Status: {patient.Status}");
        if (!string.IsNullOrWhiteSpace(patient.Diagnosis)) sb.AppendLine($"- Diagnosis: {Clean(patient.Diagnosis)}");
        if (patient.TreatmentType is { } type) sb.AppendLine($"- Appliance: {type}");
        if (!string.IsNullOrWhiteSpace(patient.TreatmentPlanDescription)) sb.AppendLine($"- Treatment plan: {Clean(patient.TreatmentPlanDescription)}");
        if (patient.TreatmentStartDate is { } start)
        {
            sb.AppendLine($"- In treatment for: {Months(MonthsBetween(start, now))} (started {start:yyyy-MM-dd})");
            if (patient.EstimatedEndDate is { } end)
                sb.AppendLine($"- Planned end: {end:yyyy-MM-dd} ({(end >= now ? $"{Months(MonthsBetween(now, end))} from now" : $"{Months(MonthsBetween(end, now))} overdue")})");
        }
        if (patient.ComplianceScore > 0) sb.AppendLine($"- Compliance score: {patient.ComplianceScore.ToString("0", CultureInfo.InvariantCulture)}/100");
        if (!string.IsNullOrWhiteSpace(patient.Notes)) sb.AppendLine($"- Doctor's notes: {Clean(patient.Notes)}");

        var visitList = visits.Where(v => !v.IsDeleted).OrderByDescending(v => v.VisitDate).Take(MaxVisits).ToList();
        sb.AppendLine();
        sb.AppendLine(visitList.Count == 0 ? "VISITS: none recorded" : $"VISITS (latest {visitList.Count}, newest first)");
        foreach (var v in visitList)
        {
            var done = new List<string>();
            if (v.WireChanged) done.Add("wire changed");
            if (v.BracketReplaced) done.Add("bracket replaced");
            if (v.RubberBandsUsed) done.Add("elastics");
            sb.Append($"- {v.VisitDate:yyyy-MM-dd}: pain {v.PainLevel}");
            if (done.Count > 0) sb.Append($"; {string.Join(", ", done)}");
            if (!string.IsNullOrWhiteSpace(v.Medication)) sb.Append($"; medication: {Clean(v.Medication)}");
            if (!string.IsNullOrWhiteSpace(v.DoctorNotes)) sb.Append($"; notes: {Clean(v.DoctorNotes)}");
            sb.AppendLine();
        }

        var pains = painReports.Where(p => !p.IsDeleted).OrderByDescending(p => p.ReportDate).Take(MaxPainReports).ToList();
        if (pains.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"PATIENT PAIN REPORTS (latest {pains.Count}, newest first)");
            foreach (var p in pains)
            {
                var signs = new List<string>();
                if (p.HasBrokenWire) signs.Add("broken wire");
                if (p.HasLooseBracket) signs.Add("loose bracket");
                if (p.HasBleeding) signs.Add("bleeding");
                if (p.HasSwelling) signs.Add("swelling");
                if (p.IsEmergency) signs.Add("marked emergency");
                sb.Append($"- {p.ReportDate:yyyy-MM-dd}: pain {p.PainLevel}");
                if (signs.Count > 0) sb.Append($"; {string.Join(", ", signs)}");
                if (!string.IsNullOrWhiteSpace(p.Description)) sb.Append($"; says: {Clean(p.Description)}");
                sb.AppendLine();
            }
        }

        var appts = appointments.Where(a => !a.IsDeleted).ToList();
        if (appts.Count > 0)
        {
            var past = appts.Where(a => a.AppointmentDate <= now).ToList();
            var next = appts.Where(a => a.AppointmentDate > now && a.Status is not (AppointmentStatus.Cancelled or AppointmentStatus.NoShow))
                .OrderBy(a => a.AppointmentDate).FirstOrDefault();
            var lastDone = past.Where(a => a.Status == AppointmentStatus.Completed).OrderByDescending(a => a.AppointmentDate).FirstOrDefault();
            sb.AppendLine();
            sb.AppendLine("APPOINTMENTS");
            sb.AppendLine($"- Past: {past.Count} (completed {past.Count(a => a.Status == AppointmentStatus.Completed)}, " +
                          $"missed {past.Count(a => a.Status == AppointmentStatus.NoShow)}, cancelled {past.Count(a => a.Status == AppointmentStatus.Cancelled)})");
            if (lastDone is not null) sb.AppendLine($"- Last attended: {lastDone.AppointmentDate:yyyy-MM-dd} ({(now - lastDone.AppointmentDate).Days} days ago)");
            sb.AppendLine(next is null ? "- Next: none booked" : $"- Next: {next.AppointmentDate:yyyy-MM-dd} ({next.Type})");
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Blanks the patient's own name out of free text, and keeps notes short.</summary>
    public static string Scrub(string? text, IReadOnlyCollection<string> names)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var result = Regex.Replace(text.Trim(), @"\s+", " ");
        foreach (var name in names)
            result = Regex.Replace(result, $@"(?<!\w){Regex.Escape(name)}(?!\w)", "[patient]", RegexOptions.IgnoreCase);
        // Phone numbers and emails typed into notes.
        result = Regex.Replace(result, @"[\w.+-]+@[\w-]+\.[\w.]+", "[email]");
        result = Regex.Replace(result, @"\+?\d[\d\s-]{7,}\d", "[phone]");
        return result.Length > MaxNoteLength ? result[..MaxNoteLength] + "…" : result;
    }

    private static int AgeInYears(DateTime dob, DateTime now)
    {
        var age = now.Year - dob.Year;
        if (now < dob.AddYears(age)) age--;
        return Math.Max(age, 0);
    }

    private static string Months(int n) => n == 1 ? "1 month" : $"{n} months";

    private static int MonthsBetween(DateTime from, DateTime to) =>
        Math.Max(0, (to.Year - from.Year) * 12 + to.Month - from.Month - (to.Day < from.Day ? 1 : 0));
}
