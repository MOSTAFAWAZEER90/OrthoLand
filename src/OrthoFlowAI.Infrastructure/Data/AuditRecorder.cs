using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;

namespace OrthoFlowAI.Infrastructure.Data;

/// <summary>The signed-in person behind a request's changes.</summary>
public sealed record AuditActor(string UserId, string? IpAddress = null, string? UserAgent = null);

/// <summary>Audit action names stored in <see cref="AuditLog.Action"/>.</summary>
public static class AuditActions
{
    public const string Created = "Created";
    public const string Updated = "Updated";
    public const string Deleted = "Deleted";
    public const string Viewed = "Viewed";
    public const string Restored = "Restored";
}

/// <summary>
/// Turns the pending changes of a save into audit rows: who created, changed or deleted
/// which record. Free text (names, phones, notes, diagnosis) is never copied into the
/// log: only the names of those fields. Values are kept for statuses, dates, amounts and
/// yes/no fields, so "status Scheduled → Cancelled" can be shown.
/// </summary>
public static class AuditRecorder
{
    /// <summary>Records worth a trail. Notifications, chat, tokens and the log itself are not.</summary>
    private static readonly HashSet<Type> Audited =
    [
        typeof(Patient), typeof(Appointment), typeof(TreatmentVisit), typeof(Invoice), typeof(Payment),
        typeof(Installment), typeof(Photo), typeof(Document), typeof(Doctor), typeof(Staff),
        typeof(InventoryItem), typeof(Referral), typeof(Branch), typeof(ClinicMessagingSettings),
        typeof(Clinic), typeof(PainReport), typeof(EmergencyRequest), typeof(PatientAiReview),
    ];

    /// <summary>Bookkeeping fields that change on every save and say nothing to the reader.</summary>
    private static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(BaseEntity.CreatedAt), nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.CreatedBy),
        nameof(BaseEntity.UpdatedBy), nameof(BaseEntity.IsDeleted), nameof(TenantEntity.ClinicId),
    };

    /// <summary>Bookkeeping, and reminder flags ("Reminder1DaySent", "OverdueReminderSentAt") that are the system's doing.</summary>
    private static bool Ignored(string field) =>
        Noise.Contains(field) || field.EndsWith("Sent", StringComparison.Ordinal) || field.EndsWith("SentAt", StringComparison.Ordinal);

    /// <summary>The clinic's first code is made by itself when somebody opens the page: nobody changed anything.</summary>
    private static bool MadeByItself(PropertyEntry p) =>
        p.Metadata.Name == nameof(Clinic.ShareCode) && p.OriginalValue is null && p.CurrentValue is not null;

    private static readonly string[] SecretWords = ["password", "token", "secret", "hash", "encrypted", "apikey", "key"];

    public static bool IsSecret(string field) =>
        SecretWords.Any(w => field.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>Only non-identifying kinds of values are copied; text fields are named, not copied.</summary>
    public static bool KeepsValue(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t.IsEnum || t == typeof(bool) || t == typeof(DateTime) || t == typeof(DateOnly) || t == typeof(TimeSpan)
               || t == typeof(int) || t == typeof(long) || t == typeof(decimal) || t == typeof(double) || t == typeof(float);
    }

    public static List<AuditLog> Collect(ChangeTracker tracker, AuditActor actor, string? tenantClinicId)
    {
        var rows = new List<AuditLog>();
        foreach (var entry in tracker.Entries<BaseEntity>().ToList())
        {
            if (!Audited.Contains(entry.Entity.GetType())) continue;
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;

            var softDeleted = entry.State == EntityState.Modified
                              && entry.Property(nameof(BaseEntity.IsDeleted)) is { IsModified: true } d
                              && d.CurrentValue is true && d.OriginalValue is false;

            var restored = entry.State == EntityState.Modified
                           && entry.Property(nameof(BaseEntity.IsDeleted)) is { IsModified: true, CurrentValue: false, OriginalValue: true };

            string action;
            Dictionary<string, object?>? before = null, after = null;
            if (entry.State == EntityState.Added) action = AuditActions.Created;
            else if (entry.State == EntityState.Deleted || softDeleted) action = AuditActions.Deleted;
            else if (restored) action = AuditActions.Restored;
            else
            {
                (before, after) = Changes(entry);
                if (after.Count == 0)
                {
                    // Only bookkeeping changed (e.g. UpdatedAt): nothing to tell.
                    if (!entry.Properties.Any(p => p.IsModified && !Ignored(p.Metadata.Name) && !MadeByItself(p))) continue;
                    // Saved without old values to compare (a detached entity): still say who saved it.
                    before = after = null;
                }
                action = AuditActions.Updated;
            }

            rows.Add(new AuditLog
            {
                UserId = actor.UserId,
                ClinicId = ClinicOf(entry.Entity) ?? tenantClinicId,
                Action = action,
                EntityName = entry.Entity.GetType().Name,
                EntityId = entry.Entity.Id,
                PatientId = PatientOf(entry),
                OldValuesJson = before is null ? null : JsonSerializer.Serialize(before),
                NewValuesJson = after is null ? null : JsonSerializer.Serialize(after),
                IpAddress = actor.IpAddress,
                UserAgent = actor.UserAgent is { Length: > 500 } ua ? ua[..500] : actor.UserAgent,
                CreatedBy = actor.UserId,
            });
        }
        return rows;
    }

    private static (Dictionary<string, object?> Before, Dictionary<string, object?> After) Changes(EntityEntry entry)
    {
        var before = new Dictionary<string, object?>();
        var after = new Dictionary<string, object?>();
        foreach (var p in entry.Properties)
        {
            var name = p.Metadata.Name;
            if (!p.IsModified || Ignored(name) || MadeByItself(p) || p.Metadata.IsShadowProperty()) continue;
            if (Equals(p.OriginalValue, p.CurrentValue)) continue; // Update() marks every column modified
            if (IsSecret(name)) { before[name] = null; after[name] = null; continue; }

            var keep = KeepsValue(p.Metadata.ClrType);
            before[name] = keep ? Show(p.OriginalValue) : null;
            after[name] = keep ? Show(p.CurrentValue) : null;
        }
        return (before, after);
    }

    private static object? Show(object? value) => value switch
    {
        null => null,
        Enum e => e.ToString(),
        DateTime dt => DateTime.SpecifyKind(dt, dt.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : dt.Kind),
        _ => value,
    };

    private static string? ClinicOf(BaseEntity entity) => entity switch
    {
        TenantEntity t when !string.IsNullOrEmpty(t.ClinicId) => t.ClinicId,
        Clinic c => c.Id,
        _ => null,
    };

    private static string? PatientOf(EntityEntry<BaseEntity> entry)
    {
        if (entry.Entity is Patient p) return p.Id;
        var prop = entry.Metadata.FindProperty("PatientId");
        return prop is null ? null : entry.Property("PatientId").CurrentValue as string;
    }
}
