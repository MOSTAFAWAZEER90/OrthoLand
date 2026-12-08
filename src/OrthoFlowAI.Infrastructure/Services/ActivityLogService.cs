using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Infrastructure.Data;

namespace OrthoFlowAI.Infrastructure.Services;

/// <summary>Reads a clinic's activity log, and records who opened a patient file.</summary>
public class ActivityLogService
{
    /// <summary>Reopening the same file within this time is not logged again.</summary>
    public static readonly TimeSpan ViewDedupWindow = TimeSpan.FromMinutes(30);

    private readonly ApplicationDbContext _db;

    public ActivityLogService(ApplicationDbContext db) => _db = db;

    /// <summary>Logs that the request's user opened a patient's file (once per half hour).</summary>
    public async Task RecordPatientViewAsync(string patientId, string? clinicId, CancellationToken ct = default)
    {
        var actor = _db.AuditActor;
        if (actor is null || string.IsNullOrEmpty(clinicId)) return;

        var since = DateTime.UtcNow - ViewDedupWindow;
        var seen = await _db.AuditLogs.AnyAsync(a => a.UserId == actor.UserId && a.PatientId == patientId
                                                     && a.Action == AuditActions.Viewed && a.CreatedAt >= since, ct);
        if (seen) return;

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = actor.UserId,
            ClinicId = clinicId,
            Action = AuditActions.Viewed,
            EntityName = nameof(Patient),
            EntityId = patientId,
            PatientId = patientId,
            IpAddress = actor.IpAddress,
            CreatedBy = actor.UserId,
        });
        await _db.SaveChangesAsync(ct);
    }

    public async Task<ActivityLogPage> GetAsync(string clinicId, ActivityLogFilter filter, CancellationToken ct = default)
    {
        var page = Math.Max(1, filter.Page);
        var size = Math.Clamp(filter.PageSize, 5, 100);

        var q = _db.AuditLogs.AsNoTracking().Where(a => a.ClinicId == clinicId && !a.IsDeleted);
        if (!string.IsNullOrEmpty(filter.UserId)) q = q.Where(a => a.UserId == filter.UserId);
        if (!string.IsNullOrEmpty(filter.EntityName)) q = q.Where(a => a.EntityName == filter.EntityName);
        if (!string.IsNullOrEmpty(filter.Action)) q = q.Where(a => a.Action == filter.Action);
        if (!string.IsNullOrEmpty(filter.PatientId)) q = q.Where(a => a.PatientId == filter.PatientId);
        // Query-string dates with "Z" arrive as local time; the log is stored in UTC.
        if (filter.From is { } from) { var f = Utc(from); q = q.Where(a => a.CreatedAt >= f); }
        if (filter.To is { } to) { var t = Utc(to); q = q.Where(a => a.CreatedAt < t); }

        var total = await q.CountAsync(ct);
        var logs = await q.OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id)
            .Skip((page - 1) * size).Take(size).ToListAsync(ct);

        var userIds = logs.Where(l => l.UserId != null).Select(l => l.UserId!).Distinct().ToList();
        var users = await _db.ApplicationUsers.IgnoreQueryFilters().AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FirstName, u.LastName, u.Role })
            .ToDictionaryAsync(u => u.Id, ct);

        // Deleted patients keep their name in the log, so filters are skipped but the clinic is checked.
        var patientIds = logs.Where(l => l.PatientId != null).Select(l => l.PatientId!).Distinct().ToList();
        var patients = await _db.Patients.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.ClinicId == clinicId && patientIds.Contains(p.Id))
            .Select(p => new { p.Id, p.FirstName, p.LastName })
            .ToDictionaryAsync(p => p.Id, ct);

        return new ActivityLogPage
        {
            Page = page,
            PageSize = size,
            Total = total,
            Items = logs.Select(l =>
            {
                users.TryGetValue(l.UserId ?? "", out var u);
                var p = l.PatientId != null && patients.TryGetValue(l.PatientId, out var found) ? found : null;
                return new ActivityLogEntry
                {
                    Id = l.Id,
                    At = DateTime.SpecifyKind(l.CreatedAt, DateTimeKind.Utc),
                    UserId = l.UserId,
                    UserName = u is null ? "" : $"{u.FirstName} {u.LastName}".Trim(),
                    UserRole = u?.Role.ToString(),
                    Action = l.Action,
                    EntityName = l.EntityName,
                    EntityId = l.EntityId,
                    PatientId = l.PatientId,
                    PatientName = p is null ? null : $"{p.FirstName} {p.LastName}".Trim(),
                    IpAddress = l.IpAddress,
                    Changes = ParseChanges(l.OldValuesJson, l.NewValuesJson),
                };
            }).ToList(),
        };
    }

    /// <summary>People who appear in the clinic's log, for the "by user" filter.</summary>
    public async Task<List<ActivityUser>> GetUsersAsync(string clinicId, CancellationToken ct = default)
    {
        var ids = await _db.AuditLogs.AsNoTracking()
            .Where(a => a.ClinicId == clinicId && a.UserId != null)
            .Select(a => a.UserId!).Distinct().ToListAsync(ct);
        return await _db.ApplicationUsers.IgnoreQueryFilters().AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .OrderBy(u => u.FirstName)
            .Select(u => new ActivityUser { Id = u.Id, Name = (u.FirstName + " " + u.LastName).Trim(), Role = u.Role.ToString() })
            .ToListAsync(ct);
    }

    private static DateTime Utc(DateTime d) => d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : d;

    public static List<ActivityChange> ParseChanges(string? oldJson, string? newJson)
    {
        var before = Read(oldJson);
        var after = Read(newJson);
        return after.Keys.Union(before.Keys)
            .Select(k => new ActivityChange
            {
                Field = k,
                From = before.GetValueOrDefault(k),
                To = after.GetValueOrDefault(k),
            }).ToList();
    }

    private static Dictionary<string, string?> Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try
        {
            var raw = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json) ?? new();
            return raw.ToDictionary(kv => kv.Key, kv => kv.Value.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.String => kv.Value.GetString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => kv.Value.GetRawText(),
            });
        }
        catch (JsonException)
        {
            return new();
        }
    }
}
