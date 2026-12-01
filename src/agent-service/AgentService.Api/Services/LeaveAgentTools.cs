using System.ComponentModel;
using AgentService.Application;
using ModelContextProtocol.Server;

namespace AgentService.Api.Services;

[McpServerToolType]
public sealed class LeaveAgentTools(AgentDownstreamClient downstreamClient)
{
    [McpServerTool(Name = "get_my_balances")]
    [Description("Đọc số dư phép của nhân viên đang đăng nhập. Bỏ qua year nếu người dùng hỏi năm nay hoặc không nêu năm; hệ thống sẽ dùng năm hiện tại.")]
    public Task<string> GetMyBalances(
        [Description("Năm cụ thể cần tra cứu; để trống để dùng năm hiện tại")] int? year = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetMyBalancesAsync(year, cancellationToken);

    [McpServerTool(Name = "propose_create_leave_request")]
    [Description("Kiểm tra sơ bộ và tạo đề xuất đơn nghỉ đang chờ người dùng xác nhận; không tạo đơn nghỉ.")]
    public Task<string> ProposeCreateLeaveRequest(
        [Description("Mã loại nghỉ")] int leaveTypeId,
        [Description("Ngày bắt đầu, định dạng yyyy-MM-dd")] string startDate,
        [Description("Ngày kết thúc, định dạng yyyy-MM-dd")] string endDate,
        [Description("Lý do nghỉ")] string reason,
        CancellationToken cancellationToken) =>
        downstreamClient.ProposeCreateLeaveActionAsync(
            leaveTypeId,
            startDate,
            endDate,
            reason,
            cancellationToken);
}
