using System.Globalization;

namespace AgentService.Api.Services;

internal static class VietnameseDateContext
{
    private static readonly TimeSpan UtcOffset = TimeSpan.FromHours(7);
    private static readonly string[] Weekdays =
        ["thứ hai", "thứ ba", "thứ tư", "thứ năm", "thứ sáu", "thứ bảy", "chủ nhật"];

    public static DateOnly Today(TimeProvider timeProvider) =>
        DateOnly.FromDateTime(timeProvider.GetUtcNow().ToOffset(UtcOffset).DateTime);

    public static string GetWeekday(DateOnly date, bool capitalize = false)
    {
        var index = ((int)date.DayOfWeek + 6) % 7;
        var weekday = Weekdays[index];
        return capitalize ? $"Thứ{weekday[3..]}" : weekday;
    }

    public static string GetCurrentWeek(DateOnly today)
    {
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        return string.Join(", ", Enumerable.Range(0, 7)
            .Select(day => $"{Weekdays[day]} {monday.AddDays(day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"));
    }
}
