namespace LeaveService.Application.Common;

public abstract class LeaveAppException(string code, string message, int statusCode)
    : Exception(message)
{
    public virtual string Code { get; } = code;
    public int StatusCode { get; } = statusCode;
}

public sealed class LeaveNotFoundException(string message)
    : LeaveAppException("Not found", message, 404);

public class LeaveConflictException(string message)
    : LeaveAppException("Conflict", message, 409);

public sealed class LeaveRequestOverlapException(string message)
    : LeaveConflictException(message)
{
    public override string Code => "leave_request_overlap";
}

public sealed class LeaveUnauthorizedException(string message)
    : LeaveAppException("Unauthorized", message, 401);

public sealed class LeaveForbiddenException(string message)
    : LeaveAppException("Forbidden", message, 403);

public sealed class LeaveNoPolicyForYearException(int leaveTypeId, int year, DateOnly asOfDate)
    : LeaveAppException(
        "no_policy_for_year",
        $"No leave policy version is effective for leave type '{leaveTypeId}' in {year} on {asOfDate:yyyy-MM-dd}.",
        422)
{
    public int LeaveTypeId { get; } = leaveTypeId;
    public int Year { get; } = year;
    public DateOnly AsOfDate { get; } = asOfDate;
}

public sealed class LeaveInsufficientBalanceException(int year, decimal available, decimal requested)
    : LeaveAppException(
        "business_rule",
        $"Insufficient leave balance for {year}. Available: {available:0.##}; requested: {requested:0.##}.",
        422)
{
    public int Year { get; } = year;
    public decimal Available { get; } = available;
    public decimal Requested { get; } = requested;
}

public sealed class LeaveValidationException(
    IReadOnlyDictionary<string, string[]> errors)
    : LeaveAppException("Validation failed", "Invalid request data", 422)
{
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;
}

public sealed class DependencyUnavailableException(string dependency, Exception? inner = null)
    : Exception($"{dependency} is temporarily unavailable.", inner);
