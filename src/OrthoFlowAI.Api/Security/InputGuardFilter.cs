using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using OrthoFlowAI.Domain.Common;

namespace OrthoFlowAI.Api.Security;

/// <summary>
/// One check for everything every endpoint receives, so a new form can't forget it: choices that don't
/// exist, dates no person can have, endless texts, and page numbers below one. Without it such input
/// was saved as it came, or ended as a server error.
/// </summary>
public sealed class InputGuardFilter : IActionFilter, IOrderedFilter
{
    public const string BadValueMessage = "Something you entered isn't right. Check it and try again.";
    public const string BadDateMessage = "One of the dates isn't right. Check it and try again.";
    public const string TooLongMessage = "One of the texts is too long. Make it shorter and try again.";

    private const int MaxText = 8_000;
    private const int MaxPicture = 4_000_000;
    public const int MaxPageSize = 500;
    private const int MaxPage = 1_000_000;

    /// <summary>Pictures sent as text.</summary>
    private static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase)
        { "Logo", "ProfileImage", "SignatureData", "SignatureImageUrl" };

    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Properties = new();

    public int Order => -1000;

    public void OnActionExecuting(ActionExecutingContext context)
    {
        foreach (var (name, value) in context.ActionArguments.ToList())
        {
            if (value is int number)
            {
                context.ActionArguments[name] = KeepInRange(name, number);
                continue;
            }

            if (Problem(name, value) is { } problem)
            {
                context.Result = new BadRequestObjectResult(ApiResponse.FailResponse(problem));
                return;
            }
        }
    }

    public void OnActionExecuted(ActionExecutedContext context) { }

    internal static int KeepInRange(string name, int value) => name.ToLowerInvariant() switch
    {
        "page" or "pagenumber" => Math.Clamp(value, 1, MaxPage),
        "pagesize" or "count" => Math.Clamp(value, 1, MaxPageSize),
        "months" => Math.Clamp(value, 1, 60),
        _ => value,
    };

    internal static string? Problem(string name, object? value, int depth = 0) => value switch
    {
        null => null,
        string text => text.Length > (Pictures.Contains(name) ? MaxPicture : MaxText) ? TooLongMessage : null,
        Enum choice => IsDefined(choice) ? null : BadValueMessage,
        DateTime date => IsPossible(date) ? null : BadDateMessage,
        IFormFile or Stream or CancellationToken => null,
        IEnumerable list when depth < 5 => list.Cast<object?>().Select(x => Problem(name, x, depth + 1)).FirstOrDefault(p => p is not null),
        _ when depth < 5 && IsOurs(value.GetType()) => ProblemInside(value, depth),
        _ => null,
    };

    private static string? ProblemInside(object value, int depth)
    {
        var type = value.GetType();
        var isFilter = type.Name.Contains("Filter", StringComparison.Ordinal);
        foreach (var property in Properties.GetOrAdd(type, t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(p => p.CanRead && p.GetIndexParameters().Length == 0).ToArray()))
        {
            var inner = property.GetValue(value);
            if (inner is int number && property.CanWrite && KeepInRange(property.Name, number) is var kept && kept != number)
                property.SetValue(value, kept);

            if (inner is DateTime date)
            {
                // A filter may ask for "since ever"; an unset date that isn't required means "none".
                if (isFilter) continue;
                if (date == default && property.PropertyType == typeof(DateTime) && property.GetCustomAttribute<RequiredAttribute>() is null) continue;
            }

            if (Problem(property.Name, inner, depth + 1) is { } problem) return problem;
        }
        return null;
    }

    private static bool IsOurs(Type type) => type.Namespace?.StartsWith("OrthoFlowAI", StringComparison.Ordinal) == true;

    private static bool IsDefined(Enum choice) =>
        choice.GetType().GetCustomAttribute<FlagsAttribute>() is not null || Enum.IsDefined(choice.GetType(), choice);

    private static bool IsPossible(DateTime date) => date.Year is >= 1900 and <= 2200;
}
