using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Application.Billing;
using OrthoFlowAI.Application.Messaging;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Identity;
using IdentityUser = OrthoFlowAI.Infrastructure.Identity.ApplicationIdentityUser;

namespace OrthoFlowAI.Infrastructure.Data;

public sealed record DemoAccount(string Clinic, string Role, string Name, string Email);

public sealed record DemoClinicsStatus(string Password, List<DemoAccount> Accounts, int Clinics, int Patients);

/// <summary>
/// Made-up clinics to look around a running site with: added by themselves once when
/// Seed:DemoClinics is on, or by the super admin, who can also remove them again completely.
/// Names end in "(تجريبي)", e-mail addresses use the reserved ".example" domain and every
/// reminder is switched off, so nobody is messaged.
/// </summary>
public sealed class DemoClinics(ApplicationDbContext db, UserManager<IdentityUser> users, ApplicationRoleManager roles)
{
    /// <summary>Set on <see cref="BaseEntity.CreatedBy"/> of a demo clinic; the only thing removal looks at.</summary>
    public const string Marker = "demo-clinics";

    public const string EmailDomain = "demo.example";

    /// <summary>
    /// One easy password for all the demo accounts, the same on every site. It is public, and opens
    /// nothing but these accounts (see <see cref="KnownPasswords.OpensDemo"/>).
    /// </summary>
    public const string Password = "Owner@123";

    /// <summary>Left in the activity trail when they are added, so a restart never brings back what was removed.</summary>
    private const string AddedAction = "DemoClinicsAdded";

    /// <summary>Left once their recent work was written in the trail (demo clinics of the first version came without it).</summary>
    private const string ActivityAddedAction = "DemoActivityAdded";

    private sealed record Spec(string Name, string City, string Address, SubscriptionPlan Plan, SubscriptionStatus Status,
        int EndsInDays, int Patients, (string First, string Last) Owner, (string First, string Last)[] Doctors);

    private static readonly Spec[] Specs =
    [
        new("عيادة ابتسامة القاهرة (تجريبي)", "القاهرة", "١٢ شارع عباس العقاد، مدينة نصر", SubscriptionPlan.Professional, SubscriptionStatus.Active,
            200, 24, ("هاني", "سليمان"), [("ياسمين", "فوزي"), ("كريم", "عادل")]),
        new("مركز الإسكندرية للتقويم (تجريبي)", "الإسكندرية", "٤٥ طريق الحرية، رشدي", SubscriptionPlan.Starter, SubscriptionStatus.Active,
            25, 14, ("منى", "الشريف"), [("طارق", "حسن")]),
        new("عيادة المنصورة لتقويم الأسنان (تجريبي)", "المنصورة", "٨ شارع الجمهورية", SubscriptionPlan.Starter, SubscriptionStatus.Trial,
            5, 8, ("أحمد", "البدري"), [("سارة", "نبيل")]),
        new("عيادة طنطا (تجريبي)", "طنطا", "٣ شارع البحر", SubscriptionPlan.Starter, SubscriptionStatus.Expired,
            -10, 6, ("وليد", "منصور"), [("هبة", "صلاح")]),
    ];

    private static readonly string[] Boys = ["محمد", "أحمد", "يوسف", "عمر", "علي", "كريم", "زياد", "آدم", "سيف", "حسن", "مازن", "ياسين"];
    private static readonly string[] Girls = ["مريم", "سلمى", "نور", "حبيبة", "رنا", "ليلى", "جنى", "فريدة", "ملك", "لينا", "آية", "هنا"];
    private static readonly string[] Families = ["عبد الرحمن", "فتحي", "مصطفى", "إبراهيم", "سمير", "عادل", "حمدي", "مجدي", "طارق", "هشام", "نبيل", "وائل", "جمال", "السيد", "أشرف"];

    private static readonly (string Diagnosis, string Plan)[] Cases =
    [
        ("ازدحام في الأسنان الأمامية مع عضة عميقة", "تقويم ثابت للفكين ومتابعة شهرية"),
        ("بروز في الفك العلوي", "تقويم ثابت مع أستيك بين الفكين"),
        ("فراغات بين الأسنان", "قفل الفراغات بسلسلة مطاطية"),
        ("عضة معكوسة من ناحية واحدة", "توسيع الفك العلوي وبعدها تقويم ثابت"),
        ("عضة مفتوحة أمامية", "تقويم ثابت مع تمارين للسان"),
    ];

    private static readonly string[] VisitNotes =
    [
        "تم تغيير السلك، والتحسن ماشي كويس.", "متابعة دورية، المريض ملتزم بالأستيك.",
        "تم لزق براكيت اتفك، وتنبيه على الأكل الناشف.", "شد السلسلة المطاطية، والفراغات بتقفل.",
    ];

    public async Task<DemoClinicsStatus> StatusAsync(CancellationToken ct = default)
    {
        var clinics = await db.Clinics.IgnoreQueryFilters().Where(c => c.CreatedBy == Marker)
            .Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        var ids = clinics.Select(c => c.Id).ToList();
        var patients = await db.Patients.IgnoreQueryFilters().CountAsync(p => ids.Contains(p.ClinicId), ct);
        var accounts = (await users.Users.Where(u => u.ClinicId != null && ids.Contains(u.ClinicId)).ToListAsync(ct))
            .Select(u => new DemoAccount(clinics.First(c => c.Id == u.ClinicId).Name, u.Role, $"{u.FirstName} {u.LastName}", u.Email!))
            .OrderBy(a => a.Email, StringComparer.Ordinal).ToList();
        return new DemoClinicsStatus(Password, accounts, clinics.Count, patients);
    }

    /// <summary>For startup: adds them the first time only. Edits are kept, and removed ones stay away.</summary>
    public async Task<DemoClinicsStatus?> AddOnceAsync(CancellationToken ct = default)
    {
        if (!await db.AuditLogs.IgnoreQueryFilters().AnyAsync(a => a.Action == AddedAction, ct) && await AddAsync(ct) is { } added) return added;
        if (!await db.AuditLogs.IgnoreQueryFilters().AnyAsync(a => a.Action == ActivityAddedAction, ct))
        {
            await AddActivityAsync(ct);
            await db.SaveChangesAsync(ct);
        }
        return null;
    }

    /// <summary>Null when demo clinics are already there (remove them first to start over).</summary>
    public async Task<DemoClinicsStatus?> AddAsync(CancellationToken ct = default)
    {
        if (await db.Clinics.IgnoreQueryFilters().AnyAsync(c => c.CreatedBy == Marker, ct)) return null;

        // The trail is for what people do; these thousands of made-up rows would only bury it.
        var actor = db.AuditActor;
        db.SetAuditActor(null);
        try
        {
            // All or nothing: a site stopped half-way must not be left with half the clinics.
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var all = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
                for (var i = 0; i < Specs.Length; i++)
                    await AddClinicAsync(Specs[i], i + 1, ct);
                db.AuditLogs.Add(new AuditLog { Action = AddedAction, EntityName = nameof(Clinic) });
                await AddActivityAsync(ct);
                await db.SaveChangesAsync(ct);
                if (all is not null) await all.CommitAsync(ct);
            });
            return await StatusAsync(ct);
        }
        finally { db.SetAuditActor(actor); }
    }

    /// <summary>
    /// The last two weeks of the demo clinics as their people would have left them in the trail: visits by the
    /// doctors, payments and bookings by the reception. Every row is about a visit, payment or booking that is there.
    /// </summary>
    private async Task AddActivityAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var since = now.AddDays(-14);
        foreach (var clinic in await db.Clinics.IgnoreQueryFilters().Where(c => c.CreatedBy == Marker).ToListAsync(ct))
        {
            var clinicId = clinic.Id;
            clinic.Kind ??= ClinicKinds.Clinic; // added before clinics had a kind
            var desk = await db.Users.Where(u => u.ClinicId == clinicId && u.Role == nameof(UserRole.Receptionist)).Select(u => u.Id).FirstOrDefaultAsync(ct);
            var doctors = await db.Doctors.IgnoreQueryFilters().Where(d => d.ClinicId == clinicId).ToDictionaryAsync(d => d.Id, d => d.UserId, ct);

            // Today's patients up to now did come.
            var dayStart = ClinicClock.ToUtc(ClinicClock.Today);
            foreach (var came in await db.Appointments.IgnoreQueryFilters().Where(a => a.ClinicId == clinicId && !a.IsDeleted && a.AppointmentDate >= dayStart && a.AppointmentDate < now
                         && (a.Status == AppointmentStatus.Scheduled || a.Status == AppointmentStatus.Confirmed || a.Status == AppointmentStatus.NoShow)).ToListAsync(ct))
                came.Status = AppointmentStatus.Completed;
            await db.SaveChangesAsync(ct);

            void Did(string? who, string action, BaseEntity what, string patientId, DateTime at, string? before = null, string? after = null)
            {
                if (who is null || at >= now || at < since) return;
                db.AuditLogs.Add(new AuditLog
                {
                    ClinicId = clinicId, UserId = who, Action = action, EntityName = what.GetType().Name, EntityId = what.Id, PatientId = patientId,
                    OldValuesJson = before is null ? null : $$"""{"Status":"{{before}}"}""", NewValuesJson = after is null ? null : $$"""{"Status":"{{after}}"}""",
                    CreatedAt = at, CreatedBy = Marker,
                });
            }

            foreach (var visit in await db.TreatmentVisits.IgnoreQueryFilters().AsNoTracking().Where(v => v.ClinicId == clinicId && v.VisitDate >= since && v.VisitDate < now).ToListAsync(ct))
                Did(doctors.GetValueOrDefault(visit.DoctorId), AuditActions.Created, visit, visit.PatientId, visit.VisitDate.AddMinutes(25));
            var n = 0;
            foreach (var booking in await db.Appointments.IgnoreQueryFilters().AsNoTracking().Where(a => a.ClinicId == clinicId && a.AppointmentDate >= since)
                         .OrderBy(a => a.AppointmentDate).ToListAsync(ct))
            {
                if (booking.AppointmentDate >= now) // booked during the last days, in the clinic's opening hours
                    Did(desk, AuditActions.Created, booking, booking.PatientId, ClinicClock.ToUtc(ClinicClock.Today.AddDays(-(n % 4)).AddHours(12 + n % 9).AddMinutes(n++ * 7 % 60)));
                else if (booking.Status is AppointmentStatus.Completed or AppointmentStatus.NoShow)
                    Did(desk, AuditActions.Updated, booking, booking.PatientId, booking.AppointmentDate.AddMinutes(35), nameof(AppointmentStatus.Confirmed), booking.Status.ToString());
            }
            foreach (var payment in await db.Payments.IgnoreQueryFilters().AsNoTracking().Where(p => p.ClinicId == clinicId && p.PaymentDate >= since && p.PaymentDate < now).ToListAsync(ct))
                Did(desk, AuditActions.Created, payment, payment.PatientId, ClinicClock.ToUtc(ClinicClock.ToLocal(payment.PaymentDate).Date.AddHours(11 + n % 9).AddMinutes(n++ * 11 % 60)));
        }
        db.AuditLogs.Add(new AuditLog { Action = ActivityAddedAction, EntityName = nameof(Clinic) });
    }

    /// <summary>Deletes the demo clinics for good, with everything in them. Returns how many there were.</summary>
    public async Task<int> RemoveAsync(CancellationToken ct = default)
    {
        db.ChangeTracker.Clear();
        var clinics = await db.Clinics.IgnoreQueryFilters().Where(c => c.CreatedBy == Marker).ToListAsync(ct);
        if (clinics.Count == 0) return 0;
        var ids = clinics.Select(c => c.Id).ToList();

        var actor = db.AuditActor;
        db.SetAuditActor(null);
        try
        {
            // Every table with a clinic id, so a table added later is not forgotten. EF deletes in foreign-key order.
            foreach (var type in db.Model.GetEntityTypes().Select(t => t.ClrType).Distinct().ToList())
            {
                if (type == typeof(Clinic) || type.GetProperty("ClinicId")?.PropertyType != typeof(string)) continue;
                var rows = await (Task<List<object>>)RowsMethod.MakeGenericMethod(type).Invoke(this, [ids, ct])!;
                db.RemoveRange(rows);
            }
            var userIds = db.ChangeTracker.Entries<IdentityUser>().Select(e => e.Entity.Id).ToList();
            db.RefreshTokens.RemoveRange(await db.RefreshTokens.Where(t => userIds.Contains(t.UserId)).ToListAsync(ct));
            db.UserRoles.RemoveRange(await db.UserRoles.Where(r => userIds.Contains(r.UserId)).ToListAsync(ct));
            db.Clinics.RemoveRange(clinics);
            await db.SaveChangesAsync(ct);
            userIds.ForEach(AccountStatus.Forget); // their open sessions end now
        }
        finally { db.SetAuditActor(actor); }
        return clinics.Count;
    }

    private static readonly System.Reflection.MethodInfo RowsMethod =
        typeof(DemoClinics).GetMethod(nameof(RowsAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

    private async Task<List<object>> RowsAsync<T>(List<string> clinicIds, CancellationToken ct) where T : class =>
        (await db.Set<T>().IgnoreQueryFilters().Where(e => clinicIds.Contains(EF.Property<string>(e, "ClinicId"))).ToListAsync(ct))
        .Cast<object>().ToList();

    private async Task AddClinicAsync(Spec spec, int n, CancellationToken ct)
    {
        var rnd = new Random(1000 + n);
        var now = DateTime.UtcNow;
        var today = ClinicClock.Today;
        var phones = 0;
        string Phone() => $"+2010000{n:00}{++phones:000}"; // made-up numbers; nothing is ever sent to them

        var clinic = new Clinic
        {
            Name = spec.Name, Email = $"clinic{n}@{EmailDomain}", Phone = Phone(), Address = spec.Address, City = spec.City, Country = "مصر",
            BusinessHours = "Sat=12:00-21:00;Sun=12:00-21:00;Mon=12:00-21:00;Tue=12:00-21:00;Wed=12:00-21:00;Thu=12:00-21:00",
            WorkingDays = "Sat,Sun,Mon,Tue,Wed,Thu", PrimaryColor = "#0e7490", SecondaryColor = "#14b8a6",
            SubscriptionPlan = spec.Plan.ToString(), SubscriptionStatus = spec.Status.ToString(), Language = "ar", IsActive = true, Kind = ClinicKinds.Clinic,
            CreatedAt = now.AddMonths(-6), CreatedBy = Marker,
        };
        var branch = new Branch
        {
            ClinicId = clinic.Id, Name = "الفرع الرئيسي", Address = spec.Address, Phone = clinic.Phone, IsMainBranch = true, OperatingHours = "12:00-21:00",
        };
        db.Clinics.Add(clinic);
        db.Branches.Add(branch);
        db.Subscriptions.Add(new Subscription
        {
            ClinicId = clinic.Id, Plan = spec.Plan, Status = spec.Status, BillingPeriod = BillingPeriod.Monthly,
            Amount = spec.Plan == SubscriptionPlan.Professional ? 900 : 500, StartDate = now.AddMonths(-6), EndDate = now.AddDays(spec.EndsInDays),
            TrialEndsAt = spec.Status == SubscriptionStatus.Trial ? now.AddDays(spec.EndsInDays) : null,
            MaxPatients = spec.Plan == SubscriptionPlan.Professional ? 1000 : 300, MaxStaff = spec.Plan == SubscriptionPlan.Professional ? 10 : 2,
            MaxBranches = spec.Plan == SubscriptionPlan.Professional ? 5 : 1, CreatedBy = Marker,
        });
        db.ClinicMessagingSettings.Add(new ClinicMessagingSettings
        {
            ClinicId = clinic.Id, WhatsAppEnabled = false, AppointmentReminder7Days = false, AppointmentReminder3Days = false,
            AppointmentReminder1Day = false, AppointmentReminder2Hours = false, InstallmentReminders = false, MissedAppointmentFollowUp = false,
            BirthdayGreetings = false, WeeklyTreatmentTips = false, MonthlyProgressReport = false,
        });
        await db.SaveChangesAsync(ct);

        // ── People ─────────────────────────────────────────────────────────
        await UserAsync($"owner{n}", spec.Owner, UserRole.ClinicOwner);
        var doctors = new List<string>();
        for (var d = 0; d < spec.Doctors.Length; d++)
        {
            var user = await UserAsync(d == 0 ? $"doctor{n}" : $"doctor{n}b", spec.Doctors[d], UserRole.Doctor);
            var doctor = new Doctor
            {
                ClinicId = clinic.Id, UserId = user.Id, Specialty = "تقويم أسنان", YearsOfExperience = 6 + d * 4, ConsultationFee = 400 + d * 100, IsAcceptingPatients = true,
            };
            db.Doctors.Add(doctor);
            doctors.Add(doctor.Id);
            db.Staff.Add(new Staff { ClinicId = clinic.Id, UserId = user.Id, Position = "تقويم أسنان", Status = StaffStatus.Active, HireDate = now.AddMonths(-6) });
        }
        var desk = await UserAsync($"desk{n}", ("نورا", "كامل"), UserRole.Receptionist);
        db.Staff.Add(new Staff { ClinicId = clinic.Id, UserId = desk.Id, Position = "موظفة استقبال", Status = StaffStatus.Active, HireDate = now.AddMonths(-5) });
        await db.SaveChangesAsync(ct);

        // ── Patients, each with a diary, a file and a bill ─────────────────
        var booked = new Dictionary<(string Doctor, DateTime Day), int>();
        DateTime Slot(string doctor, int daysFromToday)
        {
            var day = today.AddDays(daysFromToday);
            while (true)
            {
                var taken = booked.GetValueOrDefault((doctor, day));
                if (day.DayOfWeek != DayOfWeek.Friday && taken < 9)
                {
                    booked[(doctor, day)] = taken + 1;
                    return ClinicClock.ToUtc(day.AddHours(12 + taken)); // 12:00, 13:00 … clinic time
                }
                day = day.AddDays(daysFromToday < 0 ? -1 : 1); // closed or full: the next day, staying on the same side of today
            }
        }

        for (var i = 0; i < spec.Patients; i++)
        {
            var girl = i % 2 == 0;
            var treatment = (TreatmentType)(i % 7);
            var months = 1 + i % 14; // how long ago the treatment started
            var started = ClinicClock.ToUtc(today.AddMonths(-months));
            var (diagnosis, plan) = Cases[i % Cases.Length];
            var finished = i % 9 == 8;
            var doctor = doctors[i % doctors.Count];
            var patient = new Patient
            {
                ClinicId = clinic.Id, BranchId = branch.Id, AssignedDoctorId = doctor,
                FirstName = (girl ? Girls : Boys)[(i / 2 + n) % 12], LastName = Families[(i * 2 + n) % Families.Length],
                Email = $"patient{n}-{i + 1}@{EmailDomain}", Phone = Phone(), Gender = girl ? Gender.Female : Gender.Male,
                DateOfBirth = new DateTime(today.Year - rnd.Next(11, 36), rnd.Next(1, 13), rnd.Next(1, 28), 0, 0, 0, DateTimeKind.Utc),
                City = spec.City, Address = $"{rnd.Next(2, 90)} {spec.City}", Diagnosis = diagnosis, TreatmentPlanDescription = plan, TreatmentType = treatment,
                TreatmentStartDate = started, EstimatedEndDate = started.AddMonths(18), Status = finished ? PatientStatus.Completed : PatientStatus.Active,
                JourneyScore = finished ? 100 : Math.Min(95, 10 + months * 6), ComplianceScore = rnd.Next(55, 100), CreatedAt = started,
            };
            db.Patients.Add(patient);

            // A visit a month since the start (the last ones only), one missed appointment here and there.
            for (var m = Math.Min(months, 4); m >= 1; m--)
            {
                var when = Slot(doctor, -(m * 28 - i % 20));
                var missed = m == 1 && i % 6 == 5;
                var appointment = Appt(patient.Id, doctor, when, missed ? AppointmentStatus.NoShow : AppointmentStatus.Completed,
                    m == months ? AppointmentType.Consultation : AppointmentType.Adjustment);
                db.Appointments.Add(appointment);
                if (missed) continue;
                db.TreatmentVisits.Add(new TreatmentVisit
                {
                    ClinicId = clinic.Id, PatientId = patient.Id, DoctorId = doctor, AppointmentId = appointment.Id, VisitDate = when,
                    WireChanged = m % 2 == 0, RubberBandsUsed = i % 3 == 0, BracketReplaced = i % 5 == 2 && m == 1, PainLevel = (PainLevel)rnd.Next(0, 5),
                    DoctorNotes = VisitNotes[(i + m) % VisitNotes.Length], NextAppointmentDate = when.AddDays(28), CreatedAt = when,
                });
            }
            if (!finished)
                db.Appointments.Add(Appt(patient.Id, doctor, Slot(doctor, i % 4 == 0 ? 0 : i % 15 + 1),
                    i % 3 == 0 ? AppointmentStatus.Scheduled : AppointmentStatus.Confirmed, i % 5 == 0 ? AppointmentType.FollowUp : AppointmentType.Adjustment));

            AddBill(patient, doctor, i, months, finished);

            if (i % 6 == 1)
                db.PainReports.Add(new PainReport
                {
                    ClinicId = clinic.Id, PatientId = patient.Id, ReportDate = now.AddDays(-i % 5 - 1), PainLevel = PainLevel.Moderate,
                    HasBrokenWire = i % 12 == 1, HasLooseBracket = i % 12 == 7, Description = "ألم بسيط بعد آخر جلسة",
                });
        }

        var stock = new (string Name, InventoryCategory Category, int Quantity, int Min, decimal Price)[]
        {
            ("براكيت معدن", InventoryCategory.Brackets, 320, 100, 18), ("براكيت سيراميك", InventoryCategory.Brackets, 40, 60, 55),
            ("سلك نيكل تيتانيوم 0.014", InventoryCategory.Wires, 75, 30, 35), ("أستيك ملوّن", InventoryCategory.Elastics, 12, 20, 25),
            ("لاصق براكيت", InventoryCategory.Adhesive, 9, 5, 420), ("جوانتيات (علبة)", InventoryCategory.Consumables, 26, 10, 130),
        };
        foreach (var s in stock)
            db.InventoryItems.Add(new InventoryItem
            {
                ClinicId = clinic.Id, BranchId = branch.Id, Name = s.Name, Category = s.Category, Quantity = s.Quantity, MinQuantity = s.Min,
                UnitPrice = s.Price, SupplierName = "مورّد تجريبي", LastRestockedAt = now.AddDays(-20),
            });
        await db.SaveChangesAsync(ct);

        // One patient of the first doctor can sign in too: three months into the treatment, next visit in a few days.
        var portal = db.Patients.Local.First(p => p.Email == $"patient{n}-3@{EmailDomain}");
        portal.UserId = (await UserAsync($"patient{n}", (portal.FirstName, portal.LastName), UserRole.Patient)).Id;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        void AddBill(Patient patient, string doctor, int i, int months, bool finished)
        {
            var total = 20000m + i % 8 * 5000m;
            var down = total / 5;
            var invoice = new Invoice
            {
                ClinicId = clinic.Id, PatientId = patient.Id, DoctorId = doctor, InvoiceNumber = $"INV-{i + 1:D6}", TotalAmount = total,
                ItemsJson = $$"""[{"description":"تقويم","amount":{{total * 0.6m:0}}},{"description":"جلسات المتابعة","amount":{{total * 0.4m:0}}}]""",
                Notes = "مقدم وأقساط شهرية", CreatedAt = patient.TreatmentStartDate!.Value,
            };
            var installments = InstallmentPlanner.Plan(total - down, 12, ClinicClock.ToLocal(invoice.CreatedAt).AddMonths(1)).Select(x => new Installment
            {
                ClinicId = clinic.Id, InvoiceId = invoice.Id, PatientId = patient.Id, Number = x.Number,
                DueDate = DateTime.SpecifyKind(x.DueDate, DateTimeKind.Utc), Amount = x.Amount,
            }).ToList();

            var paid = new List<Payment> { Pay(down, invoice.CreatedAt, 0) };
            var late = i % 4 == 1; // every fourth patient stopped paying two months ago
            foreach (var inst in installments)
            {
                var due = inst.DueDate < now && !(late && inst.DueDate > now.AddMonths(-2));
                if (!finished && !due) break;
                var when = inst.DueDate < now ? inst.DueDate : now.AddDays(-3); // finished early: settled last week
                paid.Add(Pay(inst.Amount, when, inst.Number));
                InstallmentPlanner.ApplyPayment(installments, inst.Amount, when);
            }
            var overdue = InstallmentPlanner.MarkOverdue(installments, now) > 0;

            invoice.PaidAmount = paid.Sum(p => p.Amount);
            invoice.RemainingAmount = total - invoice.PaidAmount;
            invoice.DueDate = installments.FirstOrDefault(x => x.Status != InstallmentStatus.Paid)?.DueDate;
            (invoice.Status, invoice.PaymentStatus) = invoice.RemainingAmount == 0 ? (InvoiceStatus.Paid, PaymentStatus.Paid)
                : overdue ? (InvoiceStatus.Overdue, PaymentStatus.Overdue) : (InvoiceStatus.Partial, PaymentStatus.Partial);
            patient.TotalTreatmentCost = total;
            patient.AmountPaid = invoice.PaidAmount;
            patient.AmountRemaining = invoice.RemainingAmount;

            db.Invoices.Add(invoice);
            db.Payments.AddRange(paid);
            db.Installments.AddRange(installments);

            Payment Pay(decimal amount, DateTime when, int number) => new()
            {
                ClinicId = clinic.Id, InvoiceId = invoice.Id, PatientId = patient.Id, Amount = amount, Status = "Completed",
                PaymentMethod = number % 3 == 2 ? PaymentMethod.Online : PaymentMethod.Cash, PaymentDate = when, CreatedAt = when,
            };
        }

        Appointment Appt(string patientId, string doctorId, DateTime start, AppointmentStatus status, AppointmentType type) => new()
        {
            ClinicId = clinic.Id, BranchId = branch.Id, PatientId = patientId, DoctorId = doctorId, AppointmentDate = start, EndTime = start.AddMinutes(30),
            Duration = 30, Status = status, Type = type, CreatedAt = start < now ? start.AddDays(-7) : now,
        };

        async Task<IdentityUser> UserAsync(string login, (string First, string Last) name, UserRole role)
        {
            var user = new IdentityUser
            {
                Email = $"{login}@{EmailDomain}", UserName = $"{login}@{EmailDomain}", FirstName = name.First, LastName = name.Last, PhoneNumber = Phone(),
                Role = role.ToString(), ClinicId = clinic.Id, BranchId = branch.Id, IsActive = true, Language = nameof(Language.Arabic), EmailConfirmed = true,
            };
            await SeedData.CreateUserAsync(db, users, user, Password);
            if (!await roles.AssignUserRoleAsync(user.Id, role.ToString()))
                throw new InvalidOperationException($"Could not give {user.Email} the role {role}.");
            return user;
        }
    }
}
