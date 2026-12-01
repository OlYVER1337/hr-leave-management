using System.Text.RegularExpressions;
using AgentService.Application;

namespace AgentService.Api.Services;

public sealed record ParsedLeaveRequestDraft(
    string? LeaveTypeCode,
    DateOnly? StartDate,
    DateOnly? EndDate,
    string? Reason);

public static class LeaveRequestIntentParser
{
    private static readonly Regex ExplicitReasonRegex = new(
        @"(?:l[ií]\\s*do(?:\\s+nghỉ)?|vì)\\s*(?:là)?\\s*[:：]?\\s*(?<reason>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool ShouldHandle(IReadOnlyList<AgentChatMessage> messages)
    {
        var userMessages = messages
            .Where(message => string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (userMessages.Length == 0)
        {
            return false;
        }

        if (IsCreateIntent(userMessages[^1].Content))
        {
            return true;
        }

        var hasEarlierIntent = userMessages[..^1].Any(message => IsCreateIntent(message.Content));
        if (!hasEarlierIntent)
        {
            return false;
        }

        var lastAssistant = messages.LastOrDefault(message =>
            string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase))?.Content ?? string.Empty;
        var normalizedAssistant = VietnameseDateParser.NormalizeVietnamese(lastAssistant);
        return normalizedAssistant.Contains("de chuan bi don nghi", StringComparison.Ordinal) ||
               (normalizedAssistant.Contains("loai nghi", StringComparison.Ordinal) &&
                normalizedAssistant.Contains("ngay bat dau", StringComparison.Ordinal));
    }

    public static ParsedLeaveRequestDraft? Parse(
        IReadOnlyList<AgentChatMessage> messages,
        DateOnly today)
    {
        var userMessages = messages
            .Where(message => string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))
            .Select(message => message.Content.Trim())
            .Where(content => content.Length > 0)
            .ToArray();
        if (userMessages.Length == 0 || !userMessages.Any(IsCreateIntent))
        {
            return null;
        }

        string? leaveTypeCode = null;
        foreach (var message in userMessages)
        {
            var detected = DetectLeaveType(message);
            if (detected is not null)
            {
                leaveTypeCode = detected;
            }
        }

        DateOnly? startDate = null;
        DateOnly? endDate = null;
        foreach (var message in userMessages)
        {
            var mentions = VietnameseDateParser.ExtractDates(message, today);
            if (mentions.Count >= 2)
            {
                startDate = mentions[0].Date;
                endDate = mentions[^1].Date;
                continue;
            }

            if (mentions.Count == 1)
            {
                var mention = mentions[0];
                var prefix = VietnameseDateParser.NormalizeVietnamese(message[..mention.Index]);
                var suffix = VietnameseDateParser.NormalizeVietnamese(message[(mention.Index + mention.RawText.Length)..]);
                if (prefix.Contains("den", StringComparison.Ordinal) ||
                    prefix.Contains("ket thuc", StringComparison.Ordinal) ||
                    prefix.Contains("toi", StringComparison.Ordinal) ||
                    suffix.Contains("ngay ket thuc", StringComparison.Ordinal))
                {
                    endDate = mention.Date;
                }
                else
                {
                    startDate = mention.Date;
                }
            }
        }

        string? reason = null;
        foreach (var message in userMessages)
        {
            var match = ExplicitReasonRegex.Match(message);
            if (match.Success)
            {
                var value = match.Groups["reason"].Value.Trim().TrimEnd('.', ';');
                if (value.Length > 0)
                {
                    reason = value;
                }
            }
        }

        if (reason is null)
        {
            foreach (var message in userMessages.Reverse())
            {
                var normalized = VietnameseDateParser.NormalizeVietnamese(message);
                if (IsCreateIntent(message) ||
                    DetectLeaveType(message) is not null ||
                    VietnameseDateParser.ExtractDates(message, today).Count > 0 ||
                    normalized.Contains("xac nhan", StringComparison.Ordinal) ||
                    normalized is "ok" or "oke" or "dong y" or "huy")
                {
                    continue;
                }

                if (normalized.Contains("bat dau", StringComparison.Ordinal) ||
                    normalized.Contains("ket thuc", StringComparison.Ordinal) ||
                    normalized.Contains("tu ", StringComparison.Ordinal) ||
                    normalized.Contains("den ", StringComparison.Ordinal))
                {
                    continue;
                }

                if (message.Length <= 1000)
                {
                    reason = message.Trim().TrimEnd('.', ';');
                    break;
                }
            }
        }

        return new ParsedLeaveRequestDraft(leaveTypeCode, startDate, endDate, reason);
    }

    public static bool IsCreateIntent(string value)
    {
        var normalized = VietnameseDateParser.NormalizeVietnamese(value);
        return normalized.Contains("tao don nghi", StringComparison.Ordinal) ||
               normalized.Contains("lap don nghi", StringComparison.Ordinal) ||
               normalized.Contains("dang ky nghi", StringComparison.Ordinal) ||
               normalized.Contains("huong dan toi tao don", StringComparison.Ordinal) ||
               normalized.Contains("xin nghi phep", StringComparison.Ordinal);
    }

    private static string? DetectLeaveType(string value)
    {
        var normalized = VietnameseDateParser.NormalizeVietnamese(value);
        if (normalized.Contains("nghi khong luong", StringComparison.Ordinal) ||
            normalized.Contains("phep khong luong", StringComparison.Ordinal) ||
            normalized.Contains("unpaid", StringComparison.Ordinal))
        {
            return "UNPAID";
        }

        if (normalized.Contains("nghi phep nam", StringComparison.Ordinal) ||
            normalized.Contains("phep nam", StringComparison.Ordinal) ||
            normalized.Contains("annual", StringComparison.Ordinal))
        {
            return "ANNUAL";
        }

        if (normalized.Contains("nghi om", StringComparison.Ordinal) ||
            normalized.Contains("nghi benh", StringComparison.Ordinal) ||
            normalized.Contains("sick", StringComparison.Ordinal))
        {
            return "SICK";
        }

        return null;
    }
}
