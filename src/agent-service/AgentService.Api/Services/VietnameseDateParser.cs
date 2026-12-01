using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentService.Api.Services;

public sealed record ParsedVietnameseDate(DateOnly Date, int Index, string RawText);

public static class VietnameseDateParser
{
    private static readonly Regex CandidateRegex = new(
        @"(?<iso>\\b\\d{4}-\\d{1,2}-\\d{1,2}\\b)" +
        @"|(?<numeric>\\b\\d{1,2}[/-]\\d{1,2}(?:[/-]\\d{4})?\\b)" +
        @"|(?<vietnamese>\\bngày\\s+\\d{1,2}\\s+tháng\\s+\\d{1,2}(?:\\s+năm\\s+\\d{4})?\\b)" +
        @"|(?<relative>\\b(?:ngày\\s+mốt|ngày\\s+kia|ngày\\s+mai|hôm\\s+nay|mai)\\b)" +
        @"|(?<weekday>\\b(?:thứ\\s*(?:2|hai|3|ba|4|tư|tu|5|năm|6|sáu|sau|7|bảy|bay|chủ\\s+nhật|cn))(?:\\s+tuần\\s+(?:này|sau))?\\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static IReadOnlyList<ParsedVietnameseDate> ExtractDates(string text, DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var results = new List<ParsedVietnameseDate>();
        foreach (Match match in CandidateRegex.Matches(text))
        {
            if (TryResolve(match, today, out var date))
            {
                results.Add(new ParsedVietnameseDate(date, match.Index, match.Value));
            }
        }

        return results;
    }

    public static string NormalizeVietnamese(string value)
    {
        var decomposed = value.Replace('đ', 'd').Replace('Đ', 'D')
            .Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(character);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }

    private static bool TryResolve(Match match, DateOnly today, out DateOnly date)
    {
        date = default;
        if (match.Groups["iso"].Success)
        {
            var parts = match.Value.Split('-');
            return TryCreate(parts[0], parts[1], parts[2], yearFirst: true, today.Year, out date);
        }

        if (match.Groups["numeric"].Success)
        {
            var separator = match.Value.Contains('/') ? '/' : '-';
            var parts = match.Value.Split(separator);
            return parts.Length == 2
                ? TryCreate(parts[0], parts[1], today.Year.ToString(CultureInfo.InvariantCulture), yearFirst: false, today.Year, out date)
                : TryCreate(parts[0], parts[1], parts[2], yearFirst: false, today.Year, out date);
        }

        if (match.Groups["vietnamese"].Success)
        {
            var normalized = NormalizeVietnamese(match.Value);
            var numbers = Regex.Matches(normalized, @"\\d+").Select(item => item.Value).ToArray();
            if (numbers.Length is < 2 or > 3)
            {
                return false;
            }

            var year = numbers.Length == 3 ? numbers[2] : today.Year.ToString(CultureInfo.InvariantCulture);
            return TryCreate(numbers[0], numbers[1], year, yearFirst: false, today.Year, out date);
        }

        if (match.Groups["relative"].Success)
        {
            var relative = NormalizeVietnamese(match.Value);
            date = relative switch
            {
                "hom nay" => today,
                "ngay mot" or "ngay kia" => today.AddDays(2),
                _ => today.AddDays(1)
            };
            return true;
        }

        if (match.Groups["weekday"].Success)
        {
            return TryResolveWeekday(match.Value, today, out date);
        }

        return false;
    }

    private static bool TryResolveWeekday(
        string rawValue,
        DateOnly today,
        out DateOnly date)
    {
        date = default;
        var normalized = NormalizeVietnamese(rawValue);
        var match = Regex.Match(
            normalized,
            @"thu\\s*(?<day>2|hai|3|ba|4|tu|5|nam|6|sau|7|bay|chu\\s+nhat|cn)",
            RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return false;
        }

        var day = match.Groups["day"].Value;
        var targetDay = day switch
        {
            "2" or "hai" => DayOfWeek.Monday,
            "3" or "ba" => DayOfWeek.Tuesday,
            "4" or "tu" => DayOfWeek.Wednesday,
            "5" or "nam" => DayOfWeek.Thursday,
            "6" or "sau" => DayOfWeek.Friday,
            "7" or "bay" => DayOfWeek.Saturday,
            _ => DayOfWeek.Sunday
        };

        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var dayOffset = ((int)targetDay - (int)DayOfWeek.Monday + 7) % 7;
        var resolved = monday.AddDays(dayOffset);
        if (normalized.Contains("tuan sau", StringComparison.Ordinal))
        {
            resolved = resolved.AddDays(7);
        }
        else if (!normalized.Contains("tuan nay", StringComparison.Ordinal) && resolved < today)
        {
            resolved = resolved.AddDays(7);
        }

        date = resolved;
        return true;
    }

    private static bool TryCreate(
        string first,
        string second,
        string third,
        bool yearFirst,
        int defaultYear,
        out DateOnly date)
    {
        date = default;
        if (!int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out var a) ||
            !int.TryParse(second, NumberStyles.None, CultureInfo.InvariantCulture, out var b) ||
            !int.TryParse(third, NumberStyles.None, CultureInfo.InvariantCulture, out var c))
        {
            return false;
        }

        var year = yearFirst ? a : c;
        var month = yearFirst ? b : b;
        var day = yearFirst ? c : a;
        if (third == defaultYear.ToString(CultureInfo.InvariantCulture) && !yearFirst)
        {
            year = c;
        }

        try
        {
            date = new DateOnly(year, month, day);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool TryCreate(
        string dayText,
        string monthText,
        string yearText,
        bool yearFirst,
        int defaultYear,
        out DateOnly date)
    {
        date = default;
        if (!int.TryParse(dayText, NumberStyles.None, CultureInfo.InvariantCulture, out var day) ||
            !int.TryParse(monthText, NumberStyles.None, CultureInfo.InvariantCulture, out var month) ||
            !int.TryParse(yearText, NumberStyles.None, CultureInfo.InvariantCulture, out var year))
        {
            return false;
        }

        try
        {
            date = new DateOnly(year, month, day);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }
}
