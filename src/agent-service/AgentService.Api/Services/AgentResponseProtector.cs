using System.Text.RegularExpressions;

namespace AgentService.Api.Services;

internal static class AgentResponseProtector
{
    private static readonly string[] InternalToolNames =
    [
        "get_today",
        "get_my_balances",
        "check_working_day_calendar",
        "check_my_leave_window",
        "propose_create_leave_request"
    ];
    private static readonly Regex InternalGuidPattern = new(
        @"\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex InternalIdPattern = new(
        @"\b(?:id|mã)\b[^\r\n.]{0,40}\b(?:là|:)\s*#?\d+\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex InternalPayloadPattern = new(
        @"(?is)(?:\{\s*""(?:arguments|leaveTypeId|startDate|endDate|tool|tool_call_id)""\s*:|```(?:json)?\s*\{)",
        RegexOptions.Compiled);

    internal static string Protect(string text)
    {
        if (InternalToolNames.Any(name => text.Contains(name, StringComparison.OrdinalIgnoreCase)))
        {
            return "Mình có thể hỗ trợ tra cứu số dư phép, kiểm tra đơn nghỉ hoặc chuẩn bị đơn nghỉ phép. Bạn cần hỗ trợ nội dung nào?";
        }

        if (InternalGuidPattern.IsMatch(text) ||
            InternalIdPattern.IsMatch(text) ||
            InternalPayloadPattern.IsMatch(text) ||
            text.Contains("UTC", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("expiresAt", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("mã đơn là", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("đã tạo đơn thành công", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("đã được tạo thành công", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("đơn đã được tạo", StringComparison.OrdinalIgnoreCase))
        {
            return "Tin nhắn này chưa tạo đơn. Nếu có thẻ đề xuất, hãy bấm “Xác nhận tạo đơn”; nếu chưa có thẻ, hãy gửi lại thông tin nghỉ.";
        }

        return text;
    }
}
