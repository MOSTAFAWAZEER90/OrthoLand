namespace OrthoFlowAI.Application.DTOs;

public class ActivityLogFilter
{
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 30;
    public string? UserId { get; set; }
    public string? EntityName { get; set; }
    public string? Action { get; set; }
    public string? PatientId { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
}

public class ActivityChange
{
    public string Field { get; set; } = string.Empty;
    /// <summary>Null when the field holds text that is not copied into the log.</summary>
    public string? From { get; set; }
    public string? To { get; set; }
}

public class ActivityLogEntry
{
    public string Id { get; set; } = string.Empty;
    public DateTime At { get; set; }
    public string? UserId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string? UserRole { get; set; }
    public string Action { get; set; } = string.Empty;
    public string EntityName { get; set; } = string.Empty;
    public string? EntityId { get; set; }
    public string? PatientId { get; set; }
    public string? PatientName { get; set; }
    public string? IpAddress { get; set; }
    /// <summary>Filled only for the site owner, who follows every clinic.</summary>
    public string? ClinicId { get; set; }
    public string? ClinicName { get; set; }
    public List<ActivityChange> Changes { get; set; } = new();
}

public class ActivityLogPage
{
    public List<ActivityLogEntry> Items { get; set; } = new();
    public int Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
}

public class ActivityUser
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Role { get; set; }
}
