using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Application.Messaging;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Data;

namespace OrthoFlowAI.Infrastructure.Imports;

/// <summary>
/// A clinic moving its patients in from Excel: the file is read and checked first, the clinic reviews
/// the rows, and only the rows it confirms are saved (after being checked again).
/// </summary>
public partial class PatientImport(ApplicationDbContext db)
{
    private enum Field
    {
        FullName, FirstName, LastName, Phone, Email, DateOfBirth, Gender, Address, City, Diagnosis, TreatmentType, TreatmentStart, Total, Paid, Notes,
    }

    /// <summary>Headings people really write, Arabic and English; compared without spaces, case or Arabic letter variants.</summary>
    private static readonly Dictionary<string, Field> Headings = new (Field Field, string Names)[]
    {
        (Field.FullName, "الاسم|اسم المريض|الاسم بالكامل|الاسم كامل|الاسم الثلاثي|name|full name|patient name|patient"),
        (Field.FirstName, "الاسم الأول|first name"),
        (Field.LastName, "اسم العائلة|الاسم الأخير|العائلة|باقي الاسم|last name|surname|family name"),
        (Field.Phone, "الموبايل|موبايل|رقم الموبايل|التليفون|تليفون|رقم التليفون|الهاتف|هاتف|رقم الهاتف|الجوال|جوال|رقم الجوال|واتساب|phone|phone number|mobile|mobile number|tel|telephone|whatsapp"),
        (Field.Email, "الإيميل|ايميل|البريد الإلكتروني|البريد|email|e-mail|mail"),
        (Field.DateOfBirth, "تاريخ الميلاد|الميلاد|date of birth|birth date|birthday|dob"),
        (Field.Gender, "النوع|الجنس|gender|sex"),
        (Field.Address, "العنوان|عنوان|address"),
        (Field.City, "المدينة|المحافظة|city"),
        (Field.Diagnosis, "التشخيص|الحالة المرضية|diagnosis"),
        (Field.TreatmentType, "نوع التقويم|نوع العلاج|treatment type|treatment|braces type"),
        (Field.TreatmentStart, "بداية العلاج|تاريخ بداية العلاج|تاريخ التركيب|treatment start|start date|treatment start date"),
        (Field.Total, "إجمالي التكلفة|التكلفة|الإجمالي|تكلفة العلاج|المبلغ|total|total cost|cost|treatment cost"),
        (Field.Paid, "المدفوع|اللي اتدفع|المبلغ المدفوع|paid|amount paid"),
        (Field.Notes, "ملاحظات|الملاحظات|notes|note|comments"),
    }.SelectMany(x => x.Names.Split('|').Select(n => (Key: Simplify(n), x.Field))).DistinctBy(x => x.Key).ToDictionary(x => x.Key, x => x.Field);

    public static byte[] Template(bool arabic) => Spreadsheet.Write(arabic
        ?
        [
            ["الاسم بالكامل", "الموبايل", "تاريخ الميلاد", "النوع", "المدينة", "العنوان", "التشخيص", "نوع التقويم", "بداية العلاج", "إجمالي التكلفة", "المدفوع", "ملاحظات"],
            ["مثال: منى أحمد علي", "01012345678", "25/12/2005", "أنثى", "القاهرة", "15 شارع النصر", "تزاحم في الأسنان", "معدني", "01/09/2026", "15000", "5000", "امسح السطر ده قبل الرفع"],
        ]
        :
        [
            ["Full name", "Mobile", "Date of birth", "Gender", "City", "Address", "Diagnosis", "Treatment type", "Treatment start", "Total cost", "Paid", "Notes"],
            ["Example: Mona Ahmed Ali", "01012345678", "25/12/2005", "Female", "Cairo", "15 El Nasr St.", "Crowding", "Traditional", "01/09/2026", "15000", "5000", "Delete this line before uploading"],
        ], arabic);

    // ── Reading ──

    public async Task<PatientImportPreview> PreviewAsync(byte[] file, string clinicId, CancellationToken ct = default)
    {
        var table = Spreadsheet.Read(file);

        // Some files start with the clinic's name or a date: the heading is the first line that names a patient column.
        var head = table.Take(10).ToList().FindIndex(r => r.Any(c => Headings.TryGetValue(Simplify(c), out var f) && f is Field.FullName or Field.FirstName));
        if (head < 0) throw new SpreadsheetException("Could not find a name column. Use our template, or name the column \"Name\".");

        var columns = table[head].Select(c => Headings.TryGetValue(Simplify(c), out var f) ? f : (Field?)null).ToList();
        var result = new PatientImportPreview
        {
            IgnoredColumns = table[head].Where((c, i) => c.Length > 0 && columns[i] is null).ToList(),
        };

        for (var i = head + 1; i < table.Count; i++)
        {
            string Cell(Field field)
            {
                var c = columns.IndexOf(field);
                return c >= 0 && c < table[i].Length ? table[i][c].Trim() : "";
            }

            var row = ReadRow(Cell, i + 1);
            if (!IsExample(row)) result.Rows.Add(row);
        }
        if (result.Rows.Count == 0) throw new SpreadsheetException("There are no patients in this file.");

        await CheckAsync(result.Rows, clinicId, ct);
        return result;
    }

    private static bool IsExample(PatientImportRow row) =>
        row.FirstName.StartsWith("مثال:", StringComparison.Ordinal) || row.FirstName.StartsWith("Example:", StringComparison.OrdinalIgnoreCase);

    private static PatientImportRow ReadRow(Func<Field, string> cell, int line)
    {
        var row = new PatientImportRow
        {
            Line = line,
            FirstName = cell(Field.FirstName),
            LastName = cell(Field.LastName),
            Phone = Null(CleanPhone(cell(Field.Phone))),
            Email = Null(cell(Field.Email)),
            Address = Null(cell(Field.Address)),
            City = Null(cell(Field.City)),
            Diagnosis = Null(cell(Field.Diagnosis)),
            Notes = Null(cell(Field.Notes)),
        };
        if (row.FirstName.Length == 0)
        {
            var parts = cell(Field.FullName).Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts is ["مثال:" or "Example:", ..]) parts = [string.Join(' ', parts), ""];
            row.FirstName = parts.ElementAtOrDefault(0) ?? "";
            if (row.LastName.Length == 0) row.LastName = parts.ElementAtOrDefault(1) ?? "";
        }

        // A value that can't be understood is left out and said, never guessed.
        row.DateOfBirth = Read(cell(Field.DateOfBirth), ReadDate, "The birth date was not understood and will be left empty.");
        row.TreatmentStartDate = Read(cell(Field.TreatmentStart), ReadDate, "The treatment start date was not understood and will be left empty.");
        row.Gender = Read(cell(Field.Gender), ReadGender, "The gender was not understood and will be left empty.");
        row.TreatmentType = Read(cell(Field.TreatmentType), ReadTreatment, "The treatment type was not understood and will be left empty.");
        row.TotalTreatmentCost = Read(cell(Field.Total), ReadMoney, "The total cost was not understood and will be saved as zero.") ?? 0;
        row.AmountPaid = Read(cell(Field.Paid), ReadMoney, "The paid amount was not understood and will be saved as zero.") ?? 0;
        return row;

        T? Read<T>(string text, Func<string, T?> read, string warning) where T : struct
        {
            if (text.Length == 0) return null;
            var value = read(text);
            if (value is null) row.Warnings.Add(warning);
            return value;
        }
    }

    private static string? Null(string s) => s.Length == 0 ? null : s;

    // ── Checking ──

    /// <summary>The same checks before showing the rows and again before saving them.</summary>
    private async Task CheckAsync(List<PatientImportRow> rows, string clinicId, CancellationToken ct)
    {
        // The whole clinic, not only the doctor's own patients: the same person shouldn't get two files.
        var known = (await db.Patients.IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.ClinicId == clinicId && !p.IsDeleted && p.Phone != null)
                .Select(p => p.Phone).ToListAsync(ct))
            .Select(p => PhoneNumbers.ToInternationalDigits(p)).OfType<string>().ToHashSet();

        foreach (var row in rows)
        {
            row.Problems.Clear();
            row.Duplicate = false;
            if (string.IsNullOrWhiteSpace(row.FirstName)) row.Problems.Add("The name is missing.");
            if (row.FirstName.Length > 100 || row.LastName.Length > 100) row.Problems.Add("The name is too long.");
            if (row.Email is { } email && (email.Length > 200 || !EmailLike().IsMatch(email))) row.Problems.Add("The email is not valid.");
            if (row.DateOfBirth is { } born && (born > DateTime.UtcNow || born.Year < 1900)) row.Problems.Add("The birth date is not possible.");
            if (row.TotalTreatmentCost is < 0 or > 100_000_000 || row.AmountPaid is < 0 or > 100_000_000) row.Problems.Add("An amount is not possible.");
            else if (row.TotalTreatmentCost > 0 && row.AmountPaid > row.TotalTreatmentCost) row.Problems.Add("The paid amount is more than the total cost.");
            if (row.Address?.Length > 500 || row.City?.Length > 100 || row.Diagnosis?.Length > 2000 || row.Notes?.Length > 2000)
                row.Problems.Add("A text is too long.");

            if (string.IsNullOrWhiteSpace(row.Phone))
            {
                Warn(row, "No mobile number: this patient will not get reminders.");
                continue;
            }
            var digits = PhoneNumbers.ToInternationalDigits(row.Phone);
            if (digits is null) row.Problems.Add("The mobile number is not valid.");
            else if (!known.Add(digits))
            {
                row.Duplicate = true;
                Warn(row, "This mobile number is already used by another patient.");
            }
        }

        static void Warn(PatientImportRow row, string text)
        {
            if (!row.Warnings.Contains(text)) row.Warnings.Add(text);
        }
    }

    // ── Saving ──

    /// <summary>Saves every row or, when one of them has a problem, none.</summary>
    public async Task<PatientImportResult> SaveAsync(PatientImportRequest request, string clinicId, string userId, CancellationToken ct = default)
    {
        if (request.Rows.Count == 0) throw new SpreadsheetException("There are no patients in this file.");
        if (request.Rows.Count >= Spreadsheet.MaxRows) throw new SpreadsheetException("The file has more than 2000 patients. Split it into smaller files.");

        var doctorId = string.IsNullOrEmpty(request.AssignedDoctorId) ? null : request.AssignedDoctorId;
        if (doctorId is not null && !await db.Doctors.AnyAsync(d => d.Id == doctorId && d.ClinicId == clinicId, ct))
            throw new SpreadsheetException("Choose a doctor from your clinic.");

        await CheckAsync(request.Rows, clinicId, ct);
        var refused = request.Rows.Where(r => r.Problems.Count > 0).ToList();
        if (refused.Count > 0) return new PatientImportResult { Refused = refused };

        foreach (var r in request.Rows)
        {
            db.Patients.Add(new Patient
            {
                ClinicId = clinicId, FirstName = r.FirstName.Trim(), LastName = (r.LastName ?? "").Trim(), Phone = Null((r.Phone ?? "").Trim()), Email = r.Email,
                DateOfBirth = r.DateOfBirth, Gender = r.Gender, Address = r.Address, City = r.City, Diagnosis = r.Diagnosis,
                TreatmentType = r.TreatmentType, TreatmentStartDate = r.TreatmentStartDate,
                TotalTreatmentCost = r.TotalTreatmentCost, AmountPaid = r.AmountPaid, AmountRemaining = Math.Max(0, r.TotalTreatmentCost - r.AmountPaid),
                Notes = r.Notes, Status = PatientStatus.Active, AssignedDoctorId = doctorId, CreatedBy = userId,
            });
        }
        await db.SaveChangesAsync(ct);
        return new PatientImportResult { Saved = request.Rows.Count };
    }

    // ── Values as people type them ──

    internal static string Digits(string text) => string.Concat(text.Select(c => c switch
    {
        >= '٠' and <= '٩' => (char)(c - '٠' + '0'),
        >= '۰' and <= '۹' => (char)(c - '۰' + '0'),
        '٫' => '.',
        '٬' => ',',
        _ => c,
    }));

    private static string Simplify(string heading)
    {
        var s = heading.Trim().ToLowerInvariant().Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ة', 'ه').Replace('ى', 'ي');
        return string.Concat(s.Where(char.IsLetter));
    }

    internal static string CleanPhone(string text)
    {
        // Two numbers in one cell ("010... / 012..."): the first is used.
        var first = Digits(text).Split('/', '\\', '،', '|', ';').FirstOrDefault(p => p.Any(char.IsDigit)) ?? "";
        if (first.EndsWith(".0", StringComparison.Ordinal)) first = first[..^2];
        var phone = string.Concat(first.Where((c, i) => char.IsAsciiDigit(c) || c == '+')).Trim();
        // Excel drops the first zero of a number: 1012345678 was 01012345678.
        return phone.Length == 10 && phone[0] == '1' && "0125".Contains(phone[1]) ? "0" + phone : phone;
    }

    /// <summary>A date at the clinic's midnight, as the rest of the site stores dates.</summary>
    public static DateTime? ReadDate(string text)
    {
        text = Digits(text).Trim();
        DateTime date;
        if (double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
        {
            if (number is >= 1900 and <= 2100 && number == Math.Floor(number)) return null; // only a year
            if (number is < 1 or > 80_000) return null;
            date = DateTime.FromOADate(number).Date; // how Excel stores dates
        }
        else
        {
            // Day first, as in Egypt and the Gulf.
            string[] formats = ["d/M/yyyy", "d-M-yyyy", "d.M.yyyy", "yyyy-M-d", "yyyy/M/d", "d/M/yy", "d-M-yy", "d MMM yyyy", "d MMMM yyyy"];
            var day = text.Split('T')[0];
            if (day.IndexOf(' ') is var space and > 0 && day[(space + 1)..].Contains(':')) day = day[..space];
            if (!DateTime.TryParseExact(day, formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out date)) return null;
        }
        return ClinicClock.ToUtc(date);
    }

    internal static decimal? ReadMoney(string text)
    {
        var s = string.Concat(Digits(text).Where(c => char.IsAsciiDigit(c) || c is '.' or ',' or '-')).Trim('.', ',');
        return decimal.TryParse(s.Replace(",", ""), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var d)
            ? Math.Round(d, 2) : null;
    }

    private static Gender? ReadGender(string text) => Simplify(text) switch
    {
        "ذكر" or "ولد" or "راجل" or "رجل" or "male" or "m" or "boy" => Gender.Male,
        "انثي" or "بنت" or "ست" or "سيده" or "female" or "f" or "girl" => Gender.Female,
        _ => null,
    };

    private static TreatmentType? ReadTreatment(string text) => Simplify(text) switch
    {
        "معدني" or "معدنيتقليدي" or "تقليدي" or "عادي" or "metal" or "metallic" or "traditional" => TreatmentType.Traditional,
        "سيراميك" or "ceramic" => TreatmentType.Ceramic,
        "شفاف" or "انفزلاين" or "invisalign" or "clear" or "aligners" or "clearaligners" => TreatmentType.Invisalign,
        "داخلي" or "لينجوال" or "lingual" => TreatmentType.Lingual,
        "ديمون" or "دايمون" or "damon" => TreatmentType.Damon,
        "ذاتيالربط" or "selfligating" => TreatmentType.SelfLigating,
        _ => null,
    };

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailLike();
}
