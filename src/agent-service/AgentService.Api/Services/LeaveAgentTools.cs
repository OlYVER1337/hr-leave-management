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

    [McpServerTool(Name = "check_working_day_calendar")]
    [Description(
        "Tra cứu ngày làm việc theo lịch HR cho một ngày hoặc khoảng ngày cụ thể, kể cả ngày trong quá khứ. " +
        "Chỉ dùng khi người dùng hỏi ngày nào là ngày làm việc/ngày nghỉ hoặc muốn kiểm tra lịch; không dùng để kiểm tra điều kiện tạo đơn. " +
        "Bắt buộc truyền ngày bắt đầu và ngày kết thúc riêng biệt, mỗi trường chỉ chứa một ngày. " +
        "Kết quả vẫn hợp lệ khi khoảng ngày có 0 ngày làm việc: trả workingDays=0 cùng các ngày không làm việc và đơn nghỉ trùng nếu có. " +
        "Công cụ chỉ đọc ngày lễ HR, ngày làm việc và đơn nghỉ trùng; không tạo hoặc thay đổi đơn nghỉ.")]
    public Task<string> CheckWorkingDayCalendar(
        [Description("Một ngày bắt đầu duy nhất, ví dụ 1/12 hoặc 01/12/2026. Cho phép ngày đã qua.")] string startDate,
        [Description("Một ngày kết thúc duy nhất, ví dụ 30/12 hoặc 30/12/2026; có thể trùng ngày bắt đầu.")] string endDate,
        CancellationToken cancellationToken = default) =>
        downstreamClient.CheckWorkingDayCalendarAsync(startDate, endDate, cancellationToken);

    [McpServerTool(Name = "check_my_leave_window")]
    [Description(
        "Kiểm tra khoảng nghỉ của chính nhân viên đang đăng nhập trước khi chuẩn bị đề xuất. " +
        "Bắt buộc truyền startDate và chọn đúng một trong workingDays (khi người dùng nêu số ngày nghỉ) hoặc endDate (khi người dùng nêu ngày kết thúc). " +
        "Backend tự tính ngày kết thúc theo ngày làm việc và ngày lễ HR nếu nhận workingDays; nếu nhận endDate thì backend kiểm tra khoảng ngày đã nêu. " +
        "Trả về endDate đã chuẩn hóa, số ngày làm việc theo từng năm, ngày làm việc quay lại và các đơn đang chờ/đã duyệt bị trùng. " +
        "Công cụ chỉ đọc dữ liệu, không tạo hoặc thay đổi đơn nghỉ.")]
    public Task<string> CheckMyLeaveWindow(
        [Description("Một biểu thức chứa đúng một ngày bắt đầu; trích riêng ngày này khỏi câu người dùng, ví dụ 3/12, ngày 03/12/2026 hoặc ngày mai. Không truyền cả câu hoặc khoảng ngày.")] string startDate,
        [Description("Số ngày làm việc người dùng muốn nghỉ; chỉ truyền khi người dùng nêu thời lượng thay vì ngày kết thúc.")] int? workingDays = null,
        [Description("Một biểu thức chứa đúng một ngày kết thúc; trích riêng ngày này khỏi câu người dùng, ví dụ 10/12 hoặc ngày 10/12/2026. Chỉ truyền khi người dùng nêu ngày kết thúc; không truyền cả câu hoặc khoảng ngày.")] string? endDate = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.CheckMyLeaveWindowAsync(startDate, workingDays, endDate, cancellationToken);

    [McpServerTool(Name = "propose_create_leave_request")]
    [Description(
        "Chuẩn bị đề xuất nghỉ phép khi đã xác định được loại nghỉ, ngày bắt đầu, ngày kết thúc và lý do từ toàn bộ hội thoại. " +
        "Suy luận loại nghỉ từ ngữ cảnh/lý do khi đủ rõ (ví dụ nghỉ vì ốm là nghỉ ốm); hỏi lại chỉ khi loại nghỉ còn mơ hồ. " +
        "Gọi check_my_leave_window trước khi gọi công cụ này. " +
        "Backend sẽ kiểm tra lại danh mục loại nghỉ, quyền, số dư, ngày làm việc và đơn trùng. " +
        "Công cụ chỉ tạo đề xuất chờ xác nhận, KHÔNG tạo đơn nghỉ thật. Người dùng phải xác nhận bằng nút trên thẻ.")]
    public Task<string> ProposeCreateLeaveRequest(
        [Description("Tên loại nghỉ được suy luận hoặc nêu rõ từ hội thoại, ví dụ nghỉ phép năm, nghỉ ốm hoặc nghỉ không lương.")] string leaveTypeName,
        [Description("Một biểu thức chứa đúng một ngày bắt đầu đã được kiểm tra, ví dụ 3/12 hoặc 03/12/2026.")] string startDate,
        [Description("Một biểu thức chứa đúng một ngày kết thúc đã được kiểm tra, ví dụ 10/12 hoặc 10/12/2026.")] string endDate,
        [Description("Lý do nghỉ do người dùng cung cấp.")] string reason,
        CancellationToken cancellationToken = default) =>
        downstreamClient.ProposeCreateLeaveActionAsync(
            leaveTypeName,
            startDate,
            endDate,
            reason,
            cancellationToken);
}
