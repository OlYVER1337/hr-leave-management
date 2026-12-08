using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentService.Api.Services;

/// <summary>
/// Normalizes model-generated tool arguments at the Agent boundary.
/// Business rules and authoritative validation remain in HR/Leave services.
/// </summary>
internal static class AgentToolArgumentNormalizer
{
    private const string DateTokenPattern =
        @"(?:hôm\s*nay|ngày\s*(?:mai|mốt|kia)|mai|mốt|kia|\d{4}-\d{1,2}-\d{1,2}|\d{1,2}(?:\s*[/.-]\s*\d{1,2}(?:\s*[/.-]\s*\d{4})?|\s*tháng\s*\d{1,2}(?:\s*năm\s*\d{4})?))";

    private static readonly Regex DateRangeRegex = new(
        $@"(?:\btừ\s*(?:ngày\s*)?|\bngày\s*)(?<start>{DateTokenPattern})\s*(?:đến|tới|[-–—])\s*(?:ngày\s*)?(?<end>{DateTokenPattern})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DashDateRangeRegex = new(
        $@"(?<start>{DateTokenPattern})\s*[-–—]\s*(?:ngày\s*)?(?<end>{DateTokenPattern})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DateMentionRegex = new(
        $@"{DateTokenPattern}|\b(?:hôm\s*nay|ngày\s*mai|ngày\s*mốt|ngày\s*kia|mai|mốt)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex NumericDateRegex = new(
        @"^(?<day>\d{1,2})\s*[/.-]\s*(?<month>\d{1,2})(?:\s*[/.-]\s*(?<year>\d{4}))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex VietnameseDateRegex = new(
        @"^(?<day>\d{1,2})\s*tháng\s*(?<month>\d{1,2})(?:\s*năm\s*(?<year>\d{4}))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex YearRegex = new(
        @"\bnăm\s*(?<year>20\d{2})\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static Dictionary<string, object?> Normalize(
        string toolName,
        IEnumerable<KeyValuePair<string, object?>> rawArguments,
        IEnumerable<(string Role, string Content)> conversation,
        DateOnly today)
    {
        var arguments = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var argument in rawArguments)
            arguments[argument.Key] = argument.Value;

        var userMessages = conversation
            .Where(message => string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))
            .TakeLast(12)
            .ToArray();

        NormalizeRequestedYear(toolName, arguments, userMessages);
        NormalizeRequestedLeaveStatus(toolName, arguments, userMessages);
        NormalizeRecentEmployeeLeaveSearch(toolName, arguments, userMessages);
        NormalizeEmployeeDepartmentGrouping(toolName, arguments, userMessages);

        var dateFields = GetDateFields(toolName);
        if (dateFields.Length == 0)
            return arguments;

        var fallbackYear = GetFallbackYear(userMessages, today.Year);
        foreach (var field in dateFields)
        {
            if (TryGetString(arguments, field, out var rawDate) &&
                TryNormalizeDate(rawDate, fallbackYear, today, out var normalizedDate))
            {
                arguments[field] = normalizedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
        }

        if (TryFindLatestExplicitDateRange(toolName, userMessages, today, out var startDate, out var endDate))
        {
            ApplyExactDateRange(toolName, arguments, startDate, endDate);
        }

        return arguments;
    }

    public static bool HasUnsubstantiatedGenericReason(
        IReadOnlyDictionary<string, object?> arguments,
        IEnumerable<(string Role, string Content)> conversation)
    {
        if (!TryGetString(arguments, "reason", out var reason))
            return true;

        var normalizedReason = NormalizeWords(reason);
        if (normalizedReason is "ly do" or "ly do nghi" or "ly do nghi phep" or "no reason provided")
            return true;

        var placeholders = new[]
        {
            "ly do viec ca nhan",
            "ly do ca nhan",
            "viec ca nhan",
            "personal reasons",
            "personal matters",
        };

        var matchingPlaceholder = placeholders.FirstOrDefault(placeholder =>
            normalizedReason.Contains(placeholder, StringComparison.Ordinal));
        if (matchingPlaceholder is null)
            return false;

        var userText = NormalizeWords(string.Join(
            " ",
            conversation
                .Where(message => string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))
                .TakeLast(4)
                .Select(message => message.Content)));

        var requiredEvidence = matchingPlaceholder switch
        {
            "ly do viec ca nhan" => "viec ca nhan",
            "ly do ca nhan" => "ca nhan",
            "personal reasons" => "personal reasons",
            "personal matters" => "personal matters",
            _ => matchingPlaceholder
        };

        return !userText.Contains(requiredEvidence, StringComparison.Ordinal);
    }

    private static string NormalizeWords(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var withoutDiacritics = new string(decomposed
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            .ToArray());
        return Regex.Replace(
            withoutDiacritics.Replace('đ', 'd').Replace('Đ', 'D').ToLowerInvariant(),
            @"[^a-z0-9]+",
            " ").Trim();
    }

    private static string[] GetDateFields(string toolName) =>
        toolName switch
        {
            "propose_create_leave_request" or "check_my_leave_window" =>
                ["startDate", "endDate"],
            "check_working_day_calendar" =>
                ["startDate", "endDate"],
            "get_hr_holidays" or "get_my_leave_calendar" or "search_employee_leave_requests" or "get_leave_request_summary" =>
                ["fromDate", "toDate"],
            _ => []
        };

    private static void NormalizeRequestedYear(
        string toolName,
        IDictionary<string, object?> arguments,
        IReadOnlyList<(string Role, string Content)> userMessages)
    {
        if (toolName is not ("get_my_balances" or "get_leave_policies") ||
            userMessages.Count == 0)
            return;

        var matches = YearRegex.Matches(userMessages[^1].Content)
            .Select(match => int.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture))
            .Distinct()
            .ToArray();

        // A single requested year can be normalized safely. Comparisons involving
        // multiple years must remain under model control and may require multiple calls.
        if (matches.Length == 1)
            arguments["year"] = matches[0];
    }

    private static void NormalizeEmployeeDepartmentGrouping(
        string toolName,
        IDictionary<string, object?> arguments,
        IReadOnlyList<(string Role, string Content)> userMessages)
    {
        if (toolName != "get_employee_summary" || userMessages.Count == 0)
            return;

        var message = NormalizeWords(userMessages[^1].Content);
        var requestsGrouping =
            message.Contains("liet ke cac phong ban", StringComparison.Ordinal) ||
            message.Contains("danh sach cac phong ban", StringComparison.Ordinal) ||
            message.Contains("tung phong", StringComparison.Ordinal) ||
            message.Contains("theo tung phong ban", StringComparison.Ordinal) ||
            message.Contains("moi phong ban", StringComparison.Ordinal) ||
            message.Contains("tong hop du lieu nhieu phong ban", StringComparison.Ordinal) ||
            message.Contains("thong ke cac phong ban", StringComparison.Ordinal) ||
            message.Contains("thong ke theo phong ban", StringComparison.Ordinal);

        if (requestsGrouping)
            arguments["groupByDepartment"] = true;
    }

    private static void NormalizeRecentEmployeeLeaveSearch(
        string toolName,
        IDictionary<string, object?> arguments,
        IReadOnlyList<(string Role, string Content)> userMessages)
    {
        if (toolName != "search_employee_leave_requests" || userMessages.Count == 0)
            return;

        static bool RequestsRecentLeaves(string text)
        {
            var normalized = NormalizeWords(text);
            return normalized.Contains("gan day", StringComparison.Ordinal) ||
                   normalized.Contains("moi nhat", StringComparison.Ordinal) ||
                   normalized.Contains("gan nhat", StringComparison.Ordinal) ||
                   normalized.Contains("recent", StringComparison.Ordinal) ||
                   normalized.Contains("latest", StringComparison.Ordinal);
        }

        var latestMessage = userMessages[^1].Content.Trim();
        var selectedEmployeeCode = Regex.IsMatch(
            latestMessage,
            @"^[A-Za-z0-9_-]{2,32}$",
            RegexOptions.CultureInvariant);
        var recentFollowUp = selectedEmployeeCode &&
            userMessages.Take(Math.Max(0, userMessages.Count - 1))
                .TakeLast(4)
                .Any(message => RequestsRecentLeaves(message.Content));

        if (RequestsRecentLeaves(latestMessage) || recentFollowUp)
            arguments["recent"] = true;
    }

    private static void NormalizeRequestedLeaveStatus(
        string toolName,
        IDictionary<string, object?> arguments,
        IReadOnlyList<(string Role, string Content)> userMessages)
    {
        if (toolName != "get_leave_request_summary" || userMessages.Count == 0)
            return;

        // Use only the latest user turn. A status from an older, unrelated query
        // must never leak into a new summary request.
        var message = NormalizeWords(userMessages[^1].Content);
        var matchedStatuses = new List<string>();

        if (message.Contains("da duyet", StringComparison.Ordinal) ||
            message.Contains("da duoc duyet", StringComparison.Ordinal) ||
            message.Contains("approved", StringComparison.Ordinal))
            matchedStatuses.Add("Approved");
        if (message.Contains("da huy", StringComparison.Ordinal) ||
            message.Contains("da duoc huy", StringComparison.Ordinal) ||
            message.Contains("bi huy", StringComparison.Ordinal) ||
            message.Contains("cancelled", StringComparison.Ordinal) ||
            message.Contains("canceled", StringComparison.Ordinal))
            matchedStatuses.Add("Cancelled");
        if (message.Contains("da tu choi", StringComparison.Ordinal) ||
            message.Contains("da duoc tu choi", StringComparison.Ordinal) ||
            message.Contains("bi tu choi", StringComparison.Ordinal) ||
            message.Contains("rejected", StringComparison.Ordinal))
            matchedStatuses.Add("Rejected");
        if (message.Contains("dang cho duyet", StringComparison.Ordinal) ||
            message.Contains("cho duyet", StringComparison.Ordinal) ||
            message.Contains("pending", StringComparison.Ordinal))
            matchedStatuses.Add("Pending");

        // A single explicit status becomes a SQL filter. No status or multiple
        // statuses must clear any model-supplied stale filter so all buckets remain visible.
        arguments["status"] = matchedStatuses.Count == 1 ? matchedStatuses[0] : null;
    }

    private static int GetFallbackYear(
        IReadOnlyList<(string Role, string Content)> userMessages,
        int currentYear)
    {
        // Only a recent year statement may supply a year for dates without one.
        // Never inherit a year from an unrelated older request or trust the model's
        // ISO year when the user explicitly supplied a date without a year.
        var earliestRelevantMessage = Math.Max(0, userMessages.Count - 4);
        for (var index = userMessages.Count - 1; index >= earliestRelevantMessage; index--)
        {
            var yearMatch = YearRegex.Match(userMessages[index].Content);
            if (yearMatch.Success &&
                int.TryParse(yearMatch.Groups["year"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var requestedYear))
                return requestedYear;
        }

        return currentYear;
    }

    private static bool TryFindLatestExplicitDateRange(
        string toolName,
        IReadOnlyList<(string Role, string Content)> userMessages,
        DateOnly today,
        out DateOnly startDate,
        out DateOnly endDate)
    {
        startDate = default;
        endDate = default;

        // A short follow-up such as a leave type/reason clarification may reuse
        // the immediately preceding date range. Never carry a range across many
        // later user turns, where it could belong to a different request.
        var earliestRelevantMessage = Math.Max(0, userMessages.Count - 4);
        for (var index = userMessages.Count - 1; index >= earliestRelevantMessage; index--)
        {
            var content = userMessages[index].Content;
            if (!DateMentionRegex.IsMatch(content))
                continue;

            var matches = DateRangeRegex.Matches(content);
            Match match;
            if (matches.Count > 0)
            {
                match = matches[matches.Count - 1];
            }
            else
            {
                match = DashDateRangeRegex.Match(content);
                if (!match.Success)
                    return false;
            }
            var fallbackYear = GetFallbackYear(userMessages, today.Year);
            var startText = match.Groups["start"].Value;
            var endText = match.Groups["end"].Value;
            if (!TryNormalizeDate(startText, fallbackYear, today, out startDate) ||
                !TryNormalizeDate(endText, fallbackYear, today, out endDate))
                return false;

            // Numeric dates without a year may cross December/January.
            // Relative dates (today/tomorrow) are already absolute and do not roll over.
            var hasExplicitYear = YearRegex.IsMatch(content);
            if (TryParseDateParts(startText, out var startParts) &&
                TryParseDateParts(endText, out var endParts))
            {
                hasExplicitYear |= startParts.Year.HasValue || endParts.Year.HasValue;

                int resolvedStartYear;
                int resolvedEndYear;
                if (startParts.Year.HasValue)
                {
                    resolvedStartYear = startParts.Year.Value;
                    resolvedEndYear = endParts.Year ?? (
                        IsBefore(endParts, startParts) ? resolvedStartYear + 1 : resolvedStartYear);
                }
                else if (endParts.Year.HasValue)
                {
                    resolvedEndYear = endParts.Year.Value;
                    resolvedStartYear = IsBefore(endParts, startParts)
                        ? resolvedEndYear - 1
                        : resolvedEndYear;
                }
                else
                {
                    resolvedStartYear = fallbackYear;
                    resolvedEndYear = IsBefore(endParts, startParts)
                        ? resolvedStartYear + 1
                        : resolvedStartYear;
                }

                try
                {
                    startDate = new DateOnly(resolvedStartYear, startParts.Month, startParts.Day);
                    endDate = new DateOnly(resolvedEndYear, endParts.Month, endParts.Day);
                }
                catch (ArgumentOutOfRangeException)
                {
                    return false;
                }
            }

            // Leave proposals/windows are future-only. When the user omits the
            // year and the requested month has already elapsed this year, use the
            // next occurrence rather than silently building a request in the past.
            // Explicit years are never shifted.
            while (!hasExplicitYear &&
                   (toolName is "propose_create_leave_request" or "check_my_leave_window") &&
                   startDate < today &&
                   startDate.Month < today.Month)
            {
                try
                {
                    startDate = startDate.AddYears(1);
                    endDate = endDate.AddYears(1);
                }
                catch (ArgumentOutOfRangeException)
                {
                    return false;
                }
            }

            return endDate >= startDate;
        }

        return false;
    }

    private static void ApplyExactDateRange(
        string toolName,
        IDictionary<string, object?> arguments,
        DateOnly startDate,
        DateOnly endDate)
    {
        var startField = toolName is "get_hr_holidays" or "get_my_leave_calendar" or "search_employee_leave_requests" or "get_leave_request_summary"
            ? "fromDate"
            : "startDate";
        var endField = toolName is "get_hr_holidays" or "get_my_leave_calendar" or "search_employee_leave_requests" or "get_leave_request_summary"
            ? "toDate"
            : "endDate";

        arguments[startField] = startDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        arguments[endField] = endDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        // An explicit "from X to Y" is a calendar-date interval, never a
        // substitute number of working days. Leave Service decides whether it
        // contains any working days and rejects it when it does not.
        if (toolName is "propose_create_leave_request" or "check_my_leave_window")
            arguments["workingDays"] = null;
    }

    private static bool TryNormalizeDate(
        string rawValue,
        int fallbackYear,
        DateOnly today,
        out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(rawValue))
            return false;

        var value = rawValue.Trim();
        if (DateOnly.TryParseExact(
            value,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date))
            return true;

        if (string.Equals(value, "hôm nay", StringComparison.OrdinalIgnoreCase))
        {
            date = today;
            return true;
        }

        if (Regex.IsMatch(value, @"^(?:ngày\s*)?mai$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            date = today.AddDays(1);
            return true;
        }

        if (Regex.IsMatch(value, @"^(?:ngày\s*)?(?:mốt|kia)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            date = today.AddDays(2);
            return true;
        }

        if (!TryParseDateParts(value, out var parts))
            return false;

        try
        {
            date = new DateOnly(parts.Year ?? fallbackYear, parts.Month, parts.Day);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool TryParseDateParts(string value, out DateParts parts)
    {
        parts = default;
        var numericMatch = NumericDateRegex.Match(value.Trim());
        if (!numericMatch.Success)
            numericMatch = VietnameseDateRegex.Match(value.Trim());
        if (!numericMatch.Success)
            return false;

        var day = int.Parse(numericMatch.Groups["day"].Value, CultureInfo.InvariantCulture);
        var month = int.Parse(numericMatch.Groups["month"].Value, CultureInfo.InvariantCulture);
        int? year = numericMatch.Groups["year"].Success
            ? int.Parse(numericMatch.Groups["year"].Value, CultureInfo.InvariantCulture)
            : null;

        if (month is < 1 or > 12 || day is < 1 or > 31)
            return false;

        parts = new DateParts(day, month, year);
        return true;
    }

    private static bool IsBefore(DateParts left, DateParts right) =>
        left.Month < right.Month || left.Month == right.Month && left.Day < right.Day;

    private static bool TryGetString(
        IReadOnlyDictionary<string, object?> arguments,
        string key,
        out string value)
    {
        if (arguments.TryGetValue(key, out var rawValue) && rawValue is not null)
        {
            value = rawValue.ToString()?.Trim() ?? string.Empty;
            return value.Length > 0;
        }

        value = string.Empty;
        return false;
    }

    private readonly record struct DateParts(int Day, int Month, int? Year);
}
