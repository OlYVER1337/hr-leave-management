using System.ComponentModel;
using System.Text.Json;
using AgentService.Application;
using ModelContextProtocol.Server;

namespace AgentService.Api.Services;

[McpServerToolType]
public sealed class LeaveAgentTools(AgentDownstreamClient downstreamClient)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [McpServerTool(Name = "get_my_balances")]
    [Description("Đọc số dư phép của nhân viên đang đăng nhập. Bỏ qua year nếu người dùng hỏi năm nay hoặc không nêu năm. status=no_data nghĩa là chưa có dữ liệu, không đồng nghĩa số dư bằng 0.")]
    public Task<string> GetMyBalances(
        [Description("Năm cụ thể cần tra cứu; để trống để dùng năm hiện tại")] int? year = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetMyBalancesSummaryAsync(year, cancellationToken);

    [McpServerTool(Name = "propose_create_leave_request")]
    [Description(
        "Chuẩn bị đề xuất nghỉ phép khi đã xác định được loại nghỉ, ngày bắt đầu, ngày kết thúc và lý do từ toàn bộ hội thoại. " +
        "Suy luận loại nghỉ từ ngữ cảnh/lý do khi đủ rõ (ví dụ nghỉ vì ốm là nghỉ ốm); hỏi lại chỉ khi loại nghỉ còn mơ hồ. " +
        "Giữ nguyên cụm ngày tương đối hoặc ngày trong tuần người dùng nói để backend tự chuẩn hóa. " +
        "Backend sẽ kiểm tra danh mục loại nghỉ, quyền, số dư, ngày làm việc và đơn trùng. " +
        "Công cụ chỉ tạo đề xuất chờ xác nhận, KHÔNG tạo đơn nghỉ thật. Người dùng phải xác nhận riêng.")]
    public Task<string> ProposeCreateLeaveRequest(
        [Description("Tên loại nghỉ được suy luận hoặc nêu rõ từ hội thoại, ví dụ nghỉ phép năm, nghỉ ốm hoặc nghỉ không lương.")] string leaveTypeName,
        [Description("Ngày bắt đầu theo đúng cách người dùng diễn đạt, ví dụ ngày mai, 2/12 hoặc 2026-12-02.")] string startDate,
        [Description("Ngày kết thúc theo đúng cách người dùng diễn đạt, ví dụ thứ sáu tuần này, 10/12 hoặc 2026-12-10.")] string endDate,
        [Description("Lý do nghỉ do người dùng cung cấp.")] string reason,
        CancellationToken cancellationToken = default) =>
        downstreamClient.ProposeCreateLeaveActionAsync(
            leaveTypeName,
            startDate,
            endDate,
            reason,
            cancellationToken);

    [McpServerTool(Name = "find_leave_type")]
    [Description("Tìm loại nghỉ đang hoạt động theo tên hoặc bí danh tiếng Việt phổ biến. Kết quả không chứa ID nội bộ. Nếu kết quả mơ hồ, hỏi người dùng chọn.")]
    public Task<string> FindLeaveType(
        [Description("Tên hoặc mã loại nghỉ người dùng yêu cầu")] string name,
        CancellationToken cancellationToken) =>
        downstreamClient.FindLeaveTypeAsync(name, cancellationToken);

    [McpServerTool(Name = "calculate_numbers")]
    [Description("Thực hiện phép tính số học bằng decimal hoặc so sánh hai số bằng add, subtract, multiply, divide, compare. Dùng công cụ này thay vì tự tính nhẩm.")]
    public string CalculateNumbers(
        [Description("Một trong các phép toán add, subtract, multiply, divide, compare")] string operation,
        [Description("Số thứ nhất")] decimal left,
        [Description("Số thứ hai")] decimal right)
    {
        var normalizedOperation = operation.Trim().ToLowerInvariant();
        if (normalizedOperation == "compare")
        {
            var comparison = left.CompareTo(right) switch
            {
                < 0 => "less_than",
                0 => "equal",
                _ => "greater_than"
            };
            return JsonSerializer.Serialize(new
            {
                status = "ok",
                operation = normalizedOperation,
                left,
                right,
                comparison
            }, JsonOptions);
        }

        if (normalizedOperation == "divide" && right == 0m)
        {
            return JsonSerializer.Serialize(new
            {
                status = "error",
                code = "division_by_zero",
                message = "Không thể chia cho 0."
            }, JsonOptions);
        }

        decimal result;
        try
        {
            switch (normalizedOperation)
            {
                case "add":
                    result = left + right;
                    break;
                case "subtract":
                    result = left - right;
                    break;
                case "multiply":
                    result = left * right;
                    break;
                case "divide":
                    result = left / right;
                    break;
                default:
                    return JsonSerializer.Serialize(new
                    {
                        status = "error",
                        code = "unsupported_operation",
                        message = "Phép toán phải là add, subtract, multiply, divide hoặc compare."
                    }, JsonOptions);
            }
        }
        catch (OverflowException)
        {
            return JsonSerializer.Serialize(new
            {
                status = "error",
                code = "numeric_overflow",
                message = "Kết quả vượt phạm vi số có thể tính."
            }, JsonOptions);
        }

        return JsonSerializer.Serialize(new
        {
            status = "ok",
            operation = normalizedOperation,
            left,
            right,
            result
        }, JsonOptions);
    }
}
