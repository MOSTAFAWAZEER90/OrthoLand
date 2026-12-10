using System.Net;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Domain.Common;

namespace OrthoFlowAI.Api.Middleware;

public class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "An unhandled exception occurred: {Message}", ex.Message);
            await HandleExceptionAsync(context, ex);
        }
    }

    public const string ChangedMeanwhileMessage = "Someone else changed this at the same moment. Open it again and retry.";
    public const string AlreadySavedMessage = "This is already saved.";
    public const string NoLongerThereMessage = "Something you chose isn't there any more. Choose again.";

    private static (int Status, string Message)? DatabaseAnswer(SqlException sql) => sql.Number switch
    {
        547 => (StatusCodes.Status400BadRequest, NoLongerThereMessage),
        2601 or 2627 => (StatusCodes.Status409Conflict, AlreadySavedMessage),
        2628 or 8152 => (StatusCodes.Status400BadRequest, Security.InputGuardFilter.TooLongMessage),
        8115 or 220 => (StatusCodes.Status400BadRequest, Security.InputGuardFilter.BadValueMessage),
        _ => null,
    };

    private static async Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        context.Response.ContentType = "application/json";

        var (statusCode, message, errors) = exception switch
        {
            Infrastructure.Data.NoLongerThereException =>
                (StatusCodes.Status400BadRequest, NoLongerThereMessage, new List<string>()),

            // Two people saved the same thing in the same moment; the second must look again.
            DbUpdateConcurrencyException =>
                (StatusCodes.Status409Conflict, ChangedMeanwhileMessage, new List<string>()),

            // What the database refuses is the sender's mistake, not a broken server.
            DbUpdateException { InnerException: SqlException sql } when DatabaseAnswer(sql) is { } answer =>
                (answer.Status, answer.Message, new List<string>()),

            ArgumentException =>
                (StatusCodes.Status400BadRequest, "Something went wrong. Try again.", new List<string>()),

            KeyNotFoundException =>
                (StatusCodes.Status404NotFound, "Resource not found", new List<string>()),

            // Thrown when a signed-in user touches another clinic's data: 403, not 401,
            // so the UI does not treat it as an expired session.
            UnauthorizedAccessException =>
                (StatusCodes.Status403Forbidden, "Forbidden", new List<string> { "You are not authorized to perform this action" }),

            // Framework messages name tables, types and settings: they stay in the log.
            InvalidOperationException =>
                (StatusCodes.Status409Conflict, "Something went wrong. Try again.", new List<string>()),

            TimeoutException =>
                (StatusCodes.Status408RequestTimeout, "Request timeout", new List<string> { "The request timed out. Please try again." }),

            NotImplementedException =>
                (StatusCodes.Status501NotImplemented, "Not implemented", new List<string> { "This feature is not yet implemented" }),

            HttpRequestException =>
                (StatusCodes.Status502BadGateway, "External service error", new List<string> { "An error occurred while communicating with an external service" }),

            TaskCanceledException =>
                (StatusCodes.Status408RequestTimeout, "Request timeout", new List<string> { "The request was cancelled due to a timeout." }),

            FormatException =>
                (StatusCodes.Status400BadRequest, "Invalid format", new List<string> { "The provided data is in an invalid format" }),

            OverflowException =>
                (StatusCodes.Status400BadRequest, "Value out of range", new List<string> { "A numeric value is out of the acceptable range" }),

            _ =>
                (StatusCodes.Status500InternalServerError, "An unexpected error occurred", new List<string> { "An internal server error occurred. Please try again later." })
        };

        context.Response.StatusCode = statusCode;

        var response = ApiResponse.FailResponse(message, errors);

        var json = JsonSerializer.Serialize(response, JsonOptions);
        await context.Response.WriteAsync(json);
    }
}
