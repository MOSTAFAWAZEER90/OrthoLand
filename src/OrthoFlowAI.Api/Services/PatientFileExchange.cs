using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Api.Storage;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Application.Messaging;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Data;

namespace OrthoFlowAI.Api.Services;

/// <summary>Who is asking: always taken from the login, never from the request body.</summary>
public sealed record FileExchangeUser(string UserId, string ClinicId, bool IsOwner);

/// <summary>
/// One patient's file moving between two clinics, and nothing else:
/// <list type="bullet">
/// <item>the asking doctor types the other clinic's code; there is no list of clinics to browse;</item>
/// <item>the asking side never learns whether the patient exists there until the other side approves;</item>
/// <item>the other side picks the patient itself and can take the approval back until the file is received;</item>
/// <item>medical data only: no invoices, payments, contracts, private notes or login.</item>
/// </list>
/// <c>db</c> is limited to the caller's clinic (and, for doctors, to their own patients).
/// The other clinic is only read in <see cref="ReceiveAsync"/>, by the exact approved patient id.
/// </summary>
public class PatientFileExchange(ApplicationDbContext db, IServiceScopeFactory scopes, PrivateFileStore files,
    ILogger<PatientFileExchange> logger)
{
    public const int MaxRequestsPerDay = 20;
    public static readonly TimeSpan TimeToAnswer = TimeSpan.FromDays(14);
    public static readonly TimeSpan TimeToReceive = TimeSpan.FromDays(7);

    /// <summary>Contracts, consent forms, invoices and insurance papers stay with the clinic that made them.</summary>
    private static readonly DocumentType[] MedicalDocuments =
        [DocumentType.MedicalHistory, DocumentType.XRay, DocumentType.Scan, DocumentType.Photo, DocumentType.Video, DocumentType.Report];

    private const string NotFound = "Request not found.";
    private const string Closed = "This request was already closed.";

    // ── Lists ──

    public async Task<PatientFileRequestsPage> GetAsync(FileExchangeUser me, CancellationToken ct = default)
    {
        var rows = await db.PatientFileRequests.AsNoTracking()
            .Where(r => r.SourceClinicId == me.ClinicId
                        || (r.RequesterClinicId == me.ClinicId && (me.IsOwner || r.RequesterUserId == me.UserId)))
            .OrderByDescending(r => r.CreatedAt).Take(200).ToListAsync(ct);

        var clinicIds = rows.SelectMany(r => new[] { r.SourceClinicId, r.RequesterClinicId }).Distinct().ToList();
        var names = await db.Clinics.IgnoreQueryFilters().AsNoTracking().Where(c => clinicIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Name, ct);

        var page = new PatientFileRequestsPage { ClinicCode = await ClinicCodeAsync(me.ClinicId, ct) };
        var mine = rows.Any(r => r.SourceClinicId == me.ClinicId) ? await MyPatientsAsync(ct) : [];
        foreach (var r in rows)
        {
            if (r.SourceClinicId == me.ClinicId)
            {
                // A request the asking side took back is none of our business any more.
                if (r.Status == PatientFileRequestStatus.Cancelled) continue;
                var candidates = Candidates(r, mine);
                // Another doctor's patient: a doctor doesn't learn that somebody asked about them.
                if (!me.IsOwner && r.DecidedByUserId != me.UserId && candidates.Count == 0) continue;
                var row = Row(r, names.GetValueOrDefault(r.RequesterClinicId));
                if (StatusOf(r) == PatientFileRequestStatus.Pending) row.Candidates = candidates;
                page.Incoming.Add(row);
            }
            else
            {
                var row = Row(r, names.GetValueOrDefault(r.SourceClinicId));
                row.ImportedPatientId = r.ImportedPatientId;
                page.Outgoing.Add(row);
            }
        }
        return page;
    }

    private static PatientFileRequestRow Row(PatientFileRequest r, string? otherClinic) => new()
    {
        Id = r.Id,
        ClinicName = otherClinic ?? "",
        RequesterName = r.RequesterName,
        PatientName = r.PatientName,
        PatientPhone = r.PatientPhone,
        Reason = r.Reason,
        Status = StatusOf(r).ToString(),
        CreatedAt = r.CreatedAt,
        ExpiresAt = r.ExpiresAt,
        DeclineReason = r.DeclineReason,
    };

    private static PatientFileRequestStatus StatusOf(PatientFileRequest r) =>
        r.Status is PatientFileRequestStatus.Pending or PatientFileRequestStatus.Approved && r.ExpiresAt < DateTime.UtcNow
            ? PatientFileRequestStatus.Expired
            : r.Status;

    private sealed record Known(string Id, string Name, string? Phone, string? Digits);

    /// <summary>The caller's own patients (the clinic and doctor limits of <c>db</c> apply).</summary>
    private async Task<List<Known>> MyPatientsAsync(CancellationToken ct) =>
        (await db.Patients.AsNoTracking().Select(p => new { p.Id, p.FirstName, p.LastName, p.Phone }).ToListAsync(ct))
        .Select(p => new Known(p.Id, $"{p.FirstName} {p.LastName}".Trim(), p.Phone, PhoneNumbers.ToInternationalDigits(p.Phone)))
        .ToList();

    private static List<FileRequestCandidate> Candidates(PatientFileRequest r, List<Known> mine)
    {
        var digits = PhoneNumbers.ToInternationalDigits(r.PatientPhone);
        return mine
            .Select(p => (Patient: p, SamePhone: digits != null && p.Digits == digits,
                SameName: string.Equals(p.Name, r.PatientName.Trim(), StringComparison.OrdinalIgnoreCase)))
            .Where(x => x.SamePhone || x.SameName)
            .OrderByDescending(x => x.SamePhone).ThenByDescending(x => x.SameName).Take(10)
            .Select(x => new FileRequestCandidate { PatientId = x.Patient.Id, Name = x.Patient.Name, Phone = x.Patient.Phone, SamePhone = x.SamePhone })
            .ToList();
    }

    // ── The clinic's code ──

    // No 0/O, 1/I/L: the code is read out over the phone.
    private const string CodeLetters = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    private async Task<string> ClinicCodeAsync(string clinicId, CancellationToken ct)
    {
        var code = await db.Clinics.Where(c => c.Id == clinicId).Select(c => c.ShareCode).FirstOrDefaultAsync(ct);
        return code ?? await NewCodeAsync(clinicId, ct);
    }

    /// <summary>Replaces the clinic's code; the old one stops working.</summary>
    public async Task<string> NewCodeAsync(string clinicId, CancellationToken ct = default)
    {
        var clinic = await db.Clinics.FirstAsync(c => c.Id == clinicId, ct);
        string code;
        do code = RandomNumberGenerator.GetString(CodeLetters, 8);
        while (await db.Clinics.IgnoreQueryFilters().AnyAsync(c => c.ShareCode == code, ct));
        clinic.ShareCode = code;
        await db.SaveChangesAsync(ct);
        return code;
    }

    // ── The asking side ──

    public async Task<ApiResponse> CreateAsync(FileExchangeUser me, CreatePatientFileRequest request, CancellationToken ct = default)
    {
        if (!request.PatientAgreed)
            return ApiResponse.FailResponse("Confirm that the patient agreed first.");
        if (PhoneNumbers.ToInternationalDigits(request.PatientPhone) is null)
            return ApiResponse.FailResponse("The patient's mobile number is not valid");

        var dayAgo = DateTime.UtcNow.AddDays(-1);
        if (await db.PatientFileRequests.CountAsync(r => r.RequesterClinicId == me.ClinicId && r.CreatedAt > dayAgo, ct) >= MaxRequestsPerDay)
            return ApiResponse.FailResponse("You sent many requests today. Try again tomorrow.");

        var code = new string(request.ClinicCode.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        var source = code.Length == 0 ? null : await db.Clinics.AsNoTracking().FirstOrDefaultAsync(c => c.ShareCode == code && c.IsActive, ct);
        if (source is null)
            return ApiResponse.FailResponse("No clinic has this code. Ask the other doctor for it again.");
        if (source.Id == me.ClinicId)
            return ApiResponse.FailResponse("This is your own clinic's code. Type the other clinic's code.");

        var phone = request.PatientPhone.Trim();
        var now = DateTime.UtcNow;
        if (await db.PatientFileRequests.AnyAsync(r => r.RequesterClinicId == me.ClinicId && r.SourceClinicId == source.Id && r.PatientPhone == phone
                && (r.Status == PatientFileRequestStatus.Pending || r.Status == PatientFileRequestStatus.Approved) && r.ExpiresAt > now, ct))
            return ApiResponse.FailResponse("You already asked this clinic for this patient's file.");

        var person = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == me.UserId, ct);
        var row = new PatientFileRequest
        {
            RequesterClinicId = me.ClinicId,
            RequesterUserId = me.UserId,
            RequesterName = $"{person?.FirstName} {person?.LastName}".Trim(),
            SourceClinicId = source.Id,
            PatientName = request.PatientName.Trim(),
            PatientPhone = phone,
            Reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim(),
            ExpiresAt = now + TimeToAnswer,
            CreatedBy = me.UserId,
        };
        db.PatientFileRequests.Add(row);
        Log(row, me, AuditActions.Created, null);
        await db.SaveChangesAsync(ct);

        await TellSourceAsync(row, "طلب ملف مريض", $"وصلك طلب ملف مريض من د. {row.RequesterName}. افتح الطلب علشان توافق أو ترفض.",
            "Patient file request", $"Dr. {row.RequesterName} is asking for a patient's file. Open it to accept or decline.");
        // The same answer whether or not that clinic knows the patient.
        return ApiResponse.SuccessResponse("Request sent");
    }

    public async Task<ApiResponse> CancelAsync(FileExchangeUser me, string id, CancellationToken ct = default)
    {
        var row = await OutgoingAsync(me, id, ct);
        if (row is null) return ApiResponse.FailResponse(NotFound);
        if (row.Status is not (PatientFileRequestStatus.Pending or PatientFileRequestStatus.Approved))
            return ApiResponse.FailResponse(Closed);
        row.Status = PatientFileRequestStatus.Cancelled;
        Log(row, me, AuditActions.Updated, null);
        return await SaveAsync(ct) ? ApiResponse.SuccessResponse() : ApiResponse.FailResponse(Closed);
    }

    private Task<PatientFileRequest?> OutgoingAsync(FileExchangeUser me, string id, CancellationToken ct) =>
        db.PatientFileRequests.FirstOrDefaultAsync(r => r.Id == id && r.RequesterClinicId == me.ClinicId
            && (me.IsOwner || r.RequesterUserId == me.UserId), ct);

    // ── The side that has the file ──

    private async Task<PatientFileRequest?> IncomingAsync(FileExchangeUser me, string id, CancellationToken ct)
    {
        var row = await db.PatientFileRequests.FirstOrDefaultAsync(r => r.Id == id && r.SourceClinicId == me.ClinicId
            && r.Status != PatientFileRequestStatus.Cancelled, ct);
        if (row is null || me.IsOwner || row.DecidedByUserId == me.UserId) return row;
        return Candidates(row, await MyPatientsAsync(ct)).Count > 0 ? row : null;
    }

    public async Task<ApiResponse<FileSharePreview>> PreviewAsync(FileExchangeUser me, string id, string patientId, CancellationToken ct = default)
    {
        var row = await IncomingAsync(me, id, ct);
        var patient = row is null ? null : await db.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == patientId && p.ClinicId == me.ClinicId, ct);
        if (row is null || patient is null) return ApiResponse<FileSharePreview>.FailResponse(NotFound);
        return ApiResponse<FileSharePreview>.SuccessResponse(new FileSharePreview
        {
            PatientName = $"{patient.FirstName} {patient.LastName}".Trim(),
            Phone = patient.Phone,
            SamePhone = PhoneNumbers.ToInternationalDigits(patient.Phone) is { } d && d == PhoneNumbers.ToInternationalDigits(row.PatientPhone),
            Visits = await db.TreatmentVisits.CountAsync(v => v.PatientId == patientId, ct),
            Photos = await db.Photos.CountAsync(p => p.PatientId == patientId && p.Url != "", ct),
            Documents = await db.Documents.CountAsync(d => d.PatientId == patientId && MedicalDocuments.Contains(d.Type), ct),
        });
    }

    public async Task<ApiResponse> ApproveAsync(FileExchangeUser me, string id, ApprovePatientFileRequest request, CancellationToken ct = default)
    {
        var row = await IncomingAsync(me, id, ct);
        if (row is null) return ApiResponse.FailResponse(NotFound);
        if (!request.PatientAgreed) return ApiResponse.FailResponse("Confirm that the patient agreed first.");
        if (StatusOf(row) != PatientFileRequestStatus.Pending) return ApiResponse.FailResponse(Closed);

        // Only a patient the approver can see: another clinic's or another doctor's is "not found".
        var patient = await db.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.PatientId && p.ClinicId == me.ClinicId, ct);
        if (patient is null) return ApiResponse.FailResponse("Patient not found.");

        row.Status = PatientFileRequestStatus.Approved;
        row.SourcePatientId = patient.Id;
        row.DecidedByUserId = me.UserId;
        row.DecidedAt = DateTime.UtcNow;
        row.ExpiresAt = DateTime.UtcNow + TimeToReceive;
        Log(row, me, AuditActions.Updated, patient.Id);
        if (!await SaveAsync(ct)) return ApiResponse.FailResponse(Closed);

        await TellRequesterAsync(row, "ملف المريض جاهز", "العيادة التانية وافقت على طلبك. افتح الطلب علشان تستلم الملف.",
            "The patient's file is ready", "The other clinic accepted your request. Open it to receive the file.");
        return ApiResponse.SuccessResponse();
    }

    /// <summary>Says no, or takes an approval back while the file wasn't received yet.</summary>
    public async Task<ApiResponse> DeclineAsync(FileExchangeUser me, string id, string? reason, CancellationToken ct = default)
    {
        var row = await IncomingAsync(me, id, ct);
        if (row is null) return ApiResponse.FailResponse(NotFound);
        if (row.Status is not (PatientFileRequestStatus.Pending or PatientFileRequestStatus.Approved))
            return ApiResponse.FailResponse(Closed);

        row.Status = PatientFileRequestStatus.Declined;
        row.SourcePatientId = null;
        row.DecidedByUserId = me.UserId;
        row.DecidedAt = DateTime.UtcNow;
        row.DeclineReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        Log(row, me, AuditActions.Updated, null);
        if (!await SaveAsync(ct)) return ApiResponse.FailResponse(Closed);

        await TellRequesterAsync(row, "طلب الملف اترفض", "العيادة التانية رفضت طلب ملف المريض.",
            "File request declined", "The other clinic declined your request for a patient's file.");
        return ApiResponse.SuccessResponse();
    }

    // ── The copy ──

    public async Task<ApiResponse<string>> ReceiveAsync(FileExchangeUser me, string id, string? existingPatientId, CancellationToken ct = default)
    {
        static ApiResponse<string> Fail(string why) => ApiResponse<string>.FailResponse(why);

        var row = await OutgoingAsync(me, id, ct);
        if (row is null) return Fail(NotFound);
        if (StatusOf(row) != PatientFileRequestStatus.Approved || row.SourcePatientId is null)
            return Fail("This file can't be received. Send a new request.");

        // The only reads that cross the clinic border: one patient, approved by id, in the approving clinic.
        var source = await db.Patients.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == row.SourcePatientId && p.ClinicId == row.SourceClinicId && !p.IsDeleted, ct);
        if (source is null) return Fail("This file can't be received. Send a new request.");
        var visits = await db.TreatmentVisits.IgnoreQueryFilters().AsNoTracking().Include(v => v.Doctor).ThenInclude(d => d.User)
            .Where(v => v.PatientId == source.Id && v.ClinicId == row.SourceClinicId && !v.IsDeleted).OrderBy(v => v.VisitDate).ToListAsync(ct);
        var photos = await db.Photos.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.PatientId == source.Id && p.ClinicId == row.SourceClinicId && !p.IsDeleted && p.Url != "").ToListAsync(ct);
        var documents = await db.Documents.IgnoreQueryFilters().AsNoTracking()
            .Where(d => d.PatientId == source.Id && d.ClinicId == row.SourceClinicId && !d.IsDeleted && MedicalDocuments.Contains(d.Type)).ToListAsync(ct);
        var clinicName = await db.Clinics.IgnoreQueryFilters().Where(c => c.Id == row.SourceClinicId).Select(c => c.Name).FirstOrDefaultAsync(ct) ?? "";

        var doctors = await db.Doctors.AsNoTracking().Where(d => d.ClinicId == me.ClinicId).Select(d => new { d.Id, d.UserId }).ToListAsync(ct);
        var doctorId = (doctors.FirstOrDefault(d => d.UserId == row.RequesterUserId) ?? doctors.FirstOrDefault())?.Id;
        if (doctorId is null) return Fail("Add a doctor to the clinic first.");

        Patient target;
        if (string.IsNullOrEmpty(existingPatientId))
        {
            target = new Patient { ClinicId = me.ClinicId, Status = PatientStatus.Active, AssignedDoctorId = doctorId, CreatedBy = me.UserId };
            db.Patients.Add(target);
        }
        else
        {
            var mine = await db.Patients.FirstOrDefaultAsync(p => p.Id == existingPatientId && p.ClinicId == me.ClinicId, ct);
            if (mine is null) return Fail("Patient not found.");
            target = mine;
        }
        FillBlanks(target, source);

        foreach (var v in visits)
        {
            var by = v.Doctor?.User is { } u ? $"{u.FirstName} {u.LastName}".Trim() : null;
            var origin = by is null ? $"[{clinicName}]" : $"[{clinicName} - {by}]";
            db.TreatmentVisits.Add(new TreatmentVisit
            {
                ClinicId = me.ClinicId, PatientId = target.Id, DoctorId = doctorId, VisitDate = v.VisitDate,
                WireChanged = v.WireChanged, BracketReplaced = v.BracketReplaced, RubberBandsUsed = v.RubberBandsUsed, PainLevel = v.PainLevel,
                // Who really did the visit must stay readable in the new clinic.
                DoctorNotes = $"{origin} {v.DoctorNotes}".Trim(), Medication = v.Medication, CreatedBy = me.UserId,
            });
        }

        var copied = new List<string>();
        try
        {
            foreach (var p in photos)
            {
                if (await CopyFileAsync(p.Url, "photos", me.ClinicId, copied, ct) is not { } url) continue;
                db.Photos.Add(new Photo
                {
                    ClinicId = me.ClinicId, PatientId = target.Id, Url = url, FileName = p.FileName, FileType = p.FileType, FileSize = p.FileSize,
                    Category = p.Category, Description = p.Description, VisitDate = p.VisitDate, CreatedBy = me.UserId,
                });
            }
            foreach (var d in documents)
            {
                if (await CopyFileAsync(d.FileUrl, "documents", me.ClinicId, copied, ct) is not { } url) continue;
                db.Documents.Add(new Document
                {
                    ClinicId = me.ClinicId, PatientId = target.Id, UploadedById = me.UserId, FileName = d.FileName, FileUrl = url, FileType = d.FileType,
                    FileSize = d.FileSize, Type = d.Type, Description = d.Description, CreatedBy = me.UserId,
                });
            }

            // Saved together with the copy: if two people press the button at once, one of them gets nothing.
            row.Status = PatientFileRequestStatus.Received;
            row.ReceivedAt = DateTime.UtcNow;
            row.ImportedPatientId = target.Id;
            Log(row, me, AuditActions.Updated, target.Id);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            foreach (var key in copied)
                if (files.ResolvePath(key) is { } path) File.Delete(path);
            if (ex is DbUpdateConcurrencyException) return Fail(Closed);
            throw;
        }

        await TellSourceAsync(row, "ملف المريض اتسلّم", $"ملف المريض اللي وافقت عليه وصل لـ د. {row.RequesterName}.",
            "Patient file received", $"Dr. {row.RequesterName} received the patient's file you approved.");
        return ApiResponse<string>.SuccessResponse(target.Id);
    }

    private static void FillBlanks(Patient to, Patient from)
    {
        static string? Pick(string? mine, string? theirs) => string.IsNullOrWhiteSpace(mine) ? theirs : mine;
        to.FirstName = Pick(to.FirstName, from.FirstName) ?? "";
        to.LastName = Pick(to.LastName, from.LastName) ?? "";
        to.Phone = Pick(to.Phone, from.Phone);
        to.Email = Pick(to.Email, from.Email);
        to.DateOfBirth ??= from.DateOfBirth;
        to.Gender ??= from.Gender;
        to.Address = Pick(to.Address, from.Address);
        to.City = Pick(to.City, from.City);
        to.EmergencyContactName = Pick(to.EmergencyContactName, from.EmergencyContactName);
        to.EmergencyContactPhone = Pick(to.EmergencyContactPhone, from.EmergencyContactPhone);
        to.Diagnosis = Pick(to.Diagnosis, from.Diagnosis);
        to.TreatmentPlanDescription = Pick(to.TreatmentPlanDescription, from.TreatmentPlanDescription);
        to.TreatmentType ??= from.TreatmentType;
        to.TreatmentStartDate ??= from.TreatmentStartDate;
        to.EstimatedEndDate ??= from.EstimatedEndDate;
    }

    /// <summary>The receiving clinic gets its own copy, so neither clinic can touch the other's files.</summary>
    private async Task<string?> CopyFileAsync(string key, string category, string clinicId, List<string> copied, CancellationToken ct)
    {
        var path = files.ResolvePath(key);
        if (path is null || !File.Exists(path)) return null;
        await using var stream = File.OpenRead(path);
        var copy = await files.SaveAsync(stream, category, clinicId, Path.GetExtension(path), ct);
        copied.Add(copy);
        return copy;
    }

    // ── Telling people ──

    private async Task<bool> SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateConcurrencyException) { return false; }
    }

    /// <summary>In the caller's own clinic log; the other clinic logs its own steps.</summary>
    private void Log(PatientFileRequest row, FileExchangeUser me, string action, string? patientId) => db.AuditLogs.Add(new AuditLog
    {
        UserId = me.UserId, ClinicId = me.ClinicId, Action = action, EntityName = nameof(PatientFileRequest), EntityId = row.Id,
        PatientId = patientId, IpAddress = db.AuditActor?.IpAddress, UserAgent = db.AuditActor?.UserAgent, CreatedBy = me.UserId,
        NewValuesJson = System.Text.Json.JsonSerializer.Serialize(new { Status = row.Status.ToString() }),
    });

    private Task TellRequesterAsync(PatientFileRequest row, string titleAr, string textAr, string titleEn, string textEn) =>
        NotifyAsync(row, row.RequesterClinicId, titleAr, textAr, titleEn, textEn, _ => Task.FromResult(new List<string> { row.RequesterUserId }));

    /// <summary>The owner, and the doctor of the patient with that phone number.</summary>
    private Task TellSourceAsync(PatientFileRequest row, string titleAr, string textAr, string titleEn, string textEn) =>
        NotifyAsync(row, row.SourceClinicId, titleAr, textAr, titleEn, textEn, async other =>
        {
            var people = await other.Users.Where(u => u.ClinicId == row.SourceClinicId && u.IsActive && u.Role == nameof(UserRole.ClinicOwner))
                .Select(u => u.Id).ToListAsync();
            var digits = PhoneNumbers.ToInternationalDigits(row.PatientPhone);
            var patients = await other.Patients.Where(p => p.ClinicId == row.SourceClinicId && p.AssignedDoctorId != null)
                .Select(p => new { p.Phone, DoctorUser = p.Doctor!.UserId }).ToListAsync();
            people.AddRange(patients.Where(p => digits != null && PhoneNumbers.ToInternationalDigits(p.Phone) == digits)
                .Select(p => p.DoctorUser).OfType<string>());
            return people;
        });

    /// <summary>
    /// Written in a separate scope that belongs to the other clinic: this request may not write there.
    /// A failed notification must not undo the request itself.
    /// </summary>
    private async Task NotifyAsync(PatientFileRequest row, string clinicId, string titleAr, string textAr, string titleEn, string textEn,
        Func<ApplicationDbContext, Task<List<string>>> people)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var other = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            other.SetClinicId(clinicId);
            var arabic = PatientMessages.IsArabic(await other.Clinics.Where(c => c.Id == clinicId).Select(c => c.Language).FirstOrDefaultAsync());
            foreach (var userId in (await people(other)).Distinct())
            {
                other.Notifications.Add(new Notification
                {
                    ClinicId = clinicId, UserId = userId, Title = arabic ? titleAr : titleEn, Message = arabic ? textAr : textEn,
                    Type = NotificationType.General, Channel = NotificationChannel.InApp,
                    RelatedEntityType = nameof(PatientFileRequest), RelatedEntityId = row.Id, CreatedBy = "system",
                });
            }
            await other.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not notify about patient file request {Id}", row.Id);
        }
    }
}
