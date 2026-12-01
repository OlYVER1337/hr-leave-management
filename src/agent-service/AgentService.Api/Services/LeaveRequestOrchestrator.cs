using System.Globalization;
using System.Text.Json;
using AgentService.Application;

namespace AgentService.Api.Services;

public interface ILeaveRequestOrchestrator
{
    Task<AgentChatResponse?> TryHandleAsync(
        IReadOnlyList<AgentChatMessage> messages,
        string authorization,
        CancellationToken cancellationToken);
}

public sealed class LeaveRequestOrchestrator(
    AgentDownstreamClient downstreamClient,
    TimeProvider timeProvider) : ILeaveRequestOrchestrator
{
    private static readonly TimeSpan BusinessOffset = TimeSpan.FromHours(7);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<AgentChatResponse?> TryHandleAsync(
        IReadOnlyList<AgentChatMessage> messages,
        string authorization,
        CancellationToken cancellationToken)
    {
        if (!LeaveRequestIntentParser.ShouldHandle(messages))
        {
            return null;
        }

        var today = DateOnly.FromDateTime(
            timeProvider.GetUtcNow().ToOffset(BusinessOffset).DateTime);
        var draft = LeaveRequestIntentParser.Parse(messages, today);
        if (draft is null)
        {
            return null;
        }

        var missing = new List<string>();
        if (draft.LeaveTypeCode is null) missing.Add("loại nghỉ (phép năm, nghỉ ốm hoặc nghỉ không lương)");
        if (!draft.StartDate.HasValue) missing.Add("ngày bắt đầu");
        if (!draft.EndDate.HasValue) missing.Add("ngày kết thúc");
        if (string.IsNullOrWhiteSpace(draft.Reason)) missing.Add("lý do nghỉ");

        if (missing.Count > 0)
        {
            return new AgentChatResponse(
                "completed",
                $"Để chuẩn bị đơn nghỉ, vui lòng cung cấp {string.Join(", ", missing)}. Bạn không cần nhập mã loại nghỉ.");
        }

        var startDate = draft.StartDate!.Value;
        var endDate = draft.EndDate!.Value;
        if (startDate < today)
        {
            return new AgentChatResponse(
                "completed",
                "Ngày bắt đầu đã qua. Vui lòng cung cấp ngày bắt đầu từ hôm nay trở đi.");
        }

        if (endDate < startDate)
        {
            return new AgentChatResponse(
                "completed",
                "Ngày kết thúc đang sớm hơn ngày bắt đầu. Vui lòng kiểm tra lại khoảng thời gian nghỉ.");
        }

        if (endDate.DayNumber - startDate.DayNumber + 1 > 366)
        {
            return new AgentChatResponse(
                "completed",
                "Khoảng thời gian nghỉ không được vượt quá 366 ngày. Vui lòng chọn lại ngày.");
        }

        var result = await downstreamClient.ProposeCreateLeaveActionByCodeAsync(
            draft.LeaveTypeCode!,
            startDate,
            endDate,
            draft.Reason!,
            cancellationToken);

        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            var status = root.TryGetProperty("status", out var statusElement)
                ? statusElement.GetString()
                : null;

            if (status == "awaiting_confirmation" &&
                root.TryGetProperty("id", out var idElement) &&
                idElement.TryGetGuid(out var id) &&
                root.TryGetProperty("summary", out var summaryElement) &&
                root.TryGetProperty("expiresAtUtc", out var expiryElement) &&
                expiryElement.TryGetDateTime(out var expiry) &&
                root.TryGetProperty("actionStatus", out var actionStatusElement))
            {
                var card = new AgentPendingActionCard(
                    id,
                    summaryElement.GetString() ?? string.Empty,
                    expiry,
                    actionStatusElement.GetString() ?? "Pending");
                return new AgentChatResponse(
                    "awaiting_confirmation",
                    "Đề xuất nghỉ phép đã được chuẩn bị. Vui lòng kiểm tra thông tin bên dưới và xác nhận để tạo đơn.",
                    card);
            }

            var code = root.TryGetProperty("code", out var codeElement)
                ? codeElement.GetString()
                : null;
            return new AgentChatResponse("completed", FriendlyError(code));
        }
        catch (JsonException)
        {
            return new AgentChatResponse(
                "completed",
                "Không thể xác minh kết quả chuẩn bị đơn nghỉ. Vui lòng thử lại sau.");
        }
    }

    private static string FriendlyError(string? code) => code switch
    {
        "invalid_year" or "invalid_request" =>
            "Thông tin ngày nghỉ chưa hợp lệ. Vui lòng kiểm tra lại ngày bắt đầu, ngày kết thúc và lý do.",
        "leave_type_not_found" or "inactive_leave_type" =>
            "Loại nghỉ bạn chọn không còn khả dụng. Vui lòng chọn phép năm, nghỉ ốm hoặc nghỉ không lương.",
        "no_working_days" =>
            "Khoảng thời gian này không có ngày làm việc theo lịch nghỉ hiện tại.",
        "balance_unavailable" or "insufficient_balance" =>
            "Không thể tạo đề xuất vì số dư phép không đủ hoặc chưa xác minh được. Vui lòng kiểm tra số dư phép.",
        "overlapping_request" =>
            "Khoảng thời gian này trùng với một đơn nghỉ đang chờ hoặc đã được duyệt.",
        "forbidden" or "unauthorized" =>
            "Tài khoản hiện tại không có quyền chuẩn bị đơn nghỉ.",
        "downstream_timeout" =>
            "Dịch vụ nhân sự phản hồi quá thời gian. Vui lòng thử lại sau.",
        "downstream_unavailable" or "downstream_error" =>
            "Dịch vụ nhân sự hiện không khả dụng. Vui lòng thử lại sau.",
        _ => "Chưa thể chuẩn bị đề xuất nghỉ phép. Vui lòng kiểm tra thông tin hoặc thử lại sau."
    };
}
