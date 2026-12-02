using System.ComponentModel;
using AgentService.Application;
using ModelContextProtocol.Server;

namespace AgentService.Api.Services;

[McpServerToolType]
public sealed class LeaveAgentTools(AgentDownstreamClient downstreamClient)
{
    [McpServerTool(Name = "get_today")]
    [Description("Lấy ngày hiện tại và thứ trong tuần theo múi giờ Việt Nam (UTC+07). Dùng khi cần hiểu các cụm ngày tương đối như hôm nay, ngày mai, ngày mốt.")]
    public string GetToday() => downstreamClient.GetToday();

    [McpServerTool(Name = "get_my_balances")]
    [Description("Đọc số dư phép của nhân viên đang đăng nhập. Bỏ qua year nếu người dùng hỏi năm nay hoặc không nêu năm. status=no_data nghĩa là chưa có dữ liệu, không đồng nghĩa số dư bằng 0.")]
    public Task<string> GetMyBalances(
        [Description("Năm cụ thể cần tra cứu; để trống để dùng năm hiện tại")] int? year = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetMyBalancesSummaryAsync(year, cancellationToken);

    [McpServerTool(Name = "check_my_leave_window")]
    [Description(
        "Kiểm tra khoảng nghỉ của chính nhân viên đang đăng nhập. " +
        "Gọi sau khi đã xác định được ngày bắt đầu và ngày kết thúc, trước khi chuẩn bị đề xuất. " +
        "Trả về số ngày làm việc theo từng năm, ngày làm việc quay lại và các đơn đang chờ/đã duyệt bị trùng. " +
        "Giữ nguyên cách diễn đạt ngày người dùng đã nói; backend tự chuẩn hóa ngày, lấy ngày lễ và kiểm tra lịch. " +
        "Công cụ chỉ đọc dữ liệu, không tạo hoặc thay đổi đơn nghỉ.")]
    public Task<string> CheckMyLeaveWindow(
        [Description("Ngày bắt đầu theo đúng cách người dùng diễn đạt, ví dụ ngày mai, 02/12 hoặc 2026-12-02.")] string startDate,
        [Description("Ngày kết thúc theo đúng cách người dùng diễn đạt, ví dụ ngày kia, thứ sáu tuần này hoặc 2026-12-04.")] string endDate,
        CancellationToken cancellationToken = default) =>
        downstreamClient.CheckMyLeaveWindowAsync(startDate, endDate, cancellationToken);

    [McpServerTool(Name = "propose_create_leave_request")]
    [Description(
        "Chuẩn bị đề xuất nghỉ phép khi đã xác định được loại nghỉ, ngày bắt đầu, ngày kết thúc và lý do từ toàn bộ hội thoại. " +
        "Suy luận loại nghỉ từ ngữ cảnh/lý do khi đủ rõ (ví dụ nghỉ vì ốm là nghỉ ốm); hỏi lại chỉ khi loại nghỉ còn mơ hồ. " +
        "Gọi check_my_leave_window trước khi gọi công cụ này. " +
        "Backend sẽ kiểm tra lại danh mục loại nghỉ, quyền, số dư, ngày làm việc và đơn trùng. " +
        "Công cụ chỉ tạo đề xuất chờ xác nhận, KHÔNG tạo đơn nghỉ thật. Người dùng phải xác nhận bằng nút trên thẻ.")]
    public Task<string> ProposeCreateLeaveRequest(
        [Description("Tên loại nghỉ được suy luận hoặc nêu rõ từ hội thoại, ví dụ nghỉ phép năm, nghỉ ốm hoặc nghỉ không lương.")] string leaveTypeName,
        [Description("Ngày bắt đầu theo đúng cách người dùng diễn đạt, ví dụ ngày mai hoặc 02/12.")] string startDate,
        [Description("Ngày kết thúc theo đúng cách người dùng diễn đạt, ví dụ ngày kia hoặc 04/12.")] string endDate,
        [Description("Lý do nghỉ do người dùng cung cấp.")] string reason,
        CancellationToken cancellationToken = default) =>
        downstreamClient.ProposeCreateLeaveActionAsync(
            leaveTypeName,
            startDate,
            endDate,
            reason,
            cancellationToken);
}
