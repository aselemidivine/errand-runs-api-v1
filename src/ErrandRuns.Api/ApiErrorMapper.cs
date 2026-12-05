using System.Text.Json;
using ErrandRuns.Application;
using ErrandRuns.Domain.Common;

namespace ErrandRuns.Api;

public sealed record ApiErrorDescriptor(
    int Status,
    string Title,
    string Code,
    string? Detail,
    IReadOnlyDictionary<string, string[]>? Errors = null);

public static class ApiErrorMapper
{
    public static ApiErrorDescriptor Map(Exception? error) => error switch
    {
        BadHttpRequestException badRequest => InvalidBody(badRequest),
        ArgumentException argument => new(400, "Invalid request", "invalid_argument",
            Safe(argument.Message, "One or more request values are invalid."),
            FieldError(argument.ParamName, Safe(argument.Message, "The value is invalid."))),
        DomainException domain => new(409, "Business rule conflict", "business_rule_violation",
            domain.Message),
        ConcurrencyConflictException conflict => new(409, "Update conflict", "concurrency_conflict",
            conflict.Message),
        KeyNotFoundException missing => new(404, "Resource not found", "not_found",
            Safe(missing.Message, "The requested resource was not found.")),
        UnauthorizedAccessException forbidden => new(403, "Access denied", "forbidden",
            Safe(forbidden.Message, "You do not have permission to perform this action.")),
        ExternalServiceException external => new(external.StatusCode, "External service unavailable",
            "external_service_error", external.Message),
        _ => new(500, "Unexpected server error", "internal_error", null)
    };

    private static ApiErrorDescriptor InvalidBody(BadHttpRequestException error)
    {
        var json = FindJsonException(error);
        var field = Field(json?.Path);
        var detail = json is null
            ? "A valid JSON request body is required. Set Content-Type to application/json and include all required fields."
            : field is null
                ? "The request body contains malformed JSON. Check property names, commas, quotes, and value types."
                : $"The value supplied for '{field}' is missing, has the wrong type, or is not supported.";
        return new(400, "Invalid request body", "invalid_json", detail,
            field is null ? null : new Dictionary<string, string[]> { [field] = [detail] });
    }

    private static JsonException? FindJsonException(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
            if (current is JsonException json) return json;
        return null;
    }

    private static string? Field(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == "$") return null;
        var value = path.TrimStart('$', '.').Split('.', '[', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return string.IsNullOrWhiteSpace(value) ? null : char.ToLowerInvariant(value[0]) + value[1..];
    }

    private static IReadOnlyDictionary<string, string[]>? FieldError(string? field, string message) =>
        string.IsNullOrWhiteSpace(field) ? null : new Dictionary<string, string[]> { [field] = [message] };

    private static string Safe(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;
}
