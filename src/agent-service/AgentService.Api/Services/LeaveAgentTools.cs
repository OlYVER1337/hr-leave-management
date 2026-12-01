using System.ComponentModel;
using AgentService.Application;
using ModelContextProtocol.Server;

namespace AgentService.Api.Services;

[McpServerToolType]
public sealed class LeaveAgentTools(AgentDownstreamClient downstreamClient)
{
    [McpServerTool(Name = "get_my_balances")]
    [Description("Đọc số dư phép năm của nhân viên đang đăng nhập. Không được suy đoán số dư.")]
    public Task<string> GetMyBalances(
        [Description("Năm cần tra cứu, dạng 4 chữ số")] int year,
        CancellationToken cancellationToken) =>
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
