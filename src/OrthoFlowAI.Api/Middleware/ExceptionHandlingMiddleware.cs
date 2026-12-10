using System.Net;
using System.Text.Json;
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

    private static async Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        context.Response.ContentType = "application/json";

        var (statusCode, message, errors) = exception switch
        {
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
