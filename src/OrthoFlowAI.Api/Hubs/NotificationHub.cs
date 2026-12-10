using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace OrthoFlowAI.Api.Hubs;

/// <summary>
/// Pushes notifications to the signed-in user. Connections only listen: the groups come from the
/// token, never from the browser. (It used to let any connection join any clinic's or user's group
/// and send to it, so one clinic could have listened to another.)
/// </summary>
[Authorize]
public class NotificationHub : Hub
{
    private readonly ILogger<NotificationHub> _logger;

    public NotificationHub(ILogger<NotificationHub> logger)
    {
        _logger = logger;
    }

    public override async Task OnConnectedAsync()
    {
        var userId = Context.UserIdentifier ?? Context.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var clinicId = Context.User?.FindFirst("clinic_id")?.Value;

        if (!string.IsNullOrEmpty(userId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"user_{userId}");
            _logger.LogInformation("User {UserId} connected to NotificationHub (ConnectionId: {ConnectionId})", userId, Context.ConnectionId);
        }

        if (!string.IsNullOrEmpty(clinicId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"clinic_{clinicId}");
            _logger.LogInformation("User joined clinic group {ClinicId} (ConnectionId: {ConnectionId})", clinicId, Context.ConnectionId);
        }

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var userId = Context.UserIdentifier ?? Context.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

        if (exception != null)
        {
            _logger.LogError(exception, "User {UserId} disconnected with error (ConnectionId: {ConnectionId})", userId, Context.ConnectionId);
        }
        else
        {
            _logger.LogInformation("User {UserId} disconnected (ConnectionId: {ConnectionId})", userId, Context.ConnectionId);
        }

        await base.OnDisconnectedAsync(exception);
    }

    public async Task Ping()
    {
        await Clients.Caller.SendAsync("Pong", new { timestamp = DateTime.UtcNow });
    }
}
