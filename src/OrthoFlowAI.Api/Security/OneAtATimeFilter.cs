using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Infrastructure.Concurrency;

namespace OrthoFlowAI.Api.Security;

/// <summary>
/// A clinic's changes are made one after the other, so each one sees what the previous one did: two
/// people can't take the same appointment or pay the same invoice twice in the same instant.
/// And a double click (the same thing sent again by the same person within seconds) is answered
/// with what the first click did instead of doing it again.
/// Other clinics never wait for this one. A patient queues only behind themselves.
/// </summary>
public sealed class OneAtATimeFilter : IAsyncActionFilter, IOrderedFilter
{
    public const string BusyMessage = "The system is busy. Wait a moment and try again.";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan DoubleClick = TimeSpan.FromSeconds(3);

    /// <summary>They talk to other companies' servers or move files, and change nothing that others could collide with.</summary>
    private static readonly HashSet<string> Free = new(StringComparer.OrdinalIgnoreCase)
        { "AI", "WhatsApp", "Auth", "ClinicMessaging", "Payments", "Photos", "Documents", "Subscriptions" };

    /// <summary>POST, but only reading.</summary>
    private static readonly HashSet<string> Reading = new(StringComparer.OrdinalIgnoreCase) { "Filter", "Preview" };

    private static readonly ConcurrentDictionary<string, (DateTime At, IActionResult Answer)> JustDone = new();

    public int Order => -900;

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        if (HttpMethods.IsGet(http.Request.Method) || context.ActionDescriptor is not ControllerActionDescriptor action
            || Free.Contains(action.ControllerName) || Reading.Contains(action.ActionName))
        {
            await next();
            return;
        }

        var userId = http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
        var clinicId = http.Items["ClinicId"]?.ToString();
        var key = string.IsNullOrEmpty(clinicId) || http.User.IsInRole("Patient") ? "user:" + userId : "clinic:" + clinicId;

        using var turn = await KeyedLock.TryEnterAsync(key, Patience, http.RequestAborted);
        if (turn is null)
        {
            context.Result = new ObjectResult(ApiResponse.FailResponse(BusyMessage)) { StatusCode = StatusCodes.Status503ServiceUnavailable };
            return;
        }

        var click = HttpMethods.IsPost(http.Request.Method) ? ClickOf(userId, http, context.ActionArguments) : null;
        if (click is not null && JustDone.TryGetValue(click, out var before) && DateTime.UtcNow - before.At < DoubleClick)
        {
            context.Result = before.Answer;
            return;
        }

        var done = await next();
        if (click is null || done.Exception is not null || done.Result is not ObjectResult { StatusCode: null or (>= 200 and < 300) }) return;

        var now = DateTime.UtcNow;
        foreach (var old in JustDone.Where(x => now - x.Value.At > DoubleClick).Select(x => x.Key).ToList()) JustDone.TryRemove(old, out _);
        JustDone[click] = (now, done.Result);
    }

    private static string? ClickOf(string userId, HttpContext http, IDictionary<string, object?> arguments)
    {
        if (userId.Length == 0 || http.Request.HasFormContentType) return null;
        var sent = JsonSerializer.SerializeToUtf8Bytes(arguments.Where(a => a.Value is not CancellationToken).OrderBy(a => a.Key).ToDictionary(a => a.Key, a => a.Value));
        return $"{userId}|{http.Request.Path}{http.Request.QueryString}|{Convert.ToHexString(SHA256.HashData(sent))}";
    }
}
