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

    [McpServerTool(Name = "get_my_leave_requests")]
    [Description(
        "Tra cứu các đơn nghỉ phép của chính nhân viên đang đăng nhập. " +
        "Dùng khi người dùng hỏi đơn của mình, đơn gần đây hoặc trạng thái đơn; không dùng để tra cứu đơn của người khác. " +
        "Có thể lọc theo một trạng thái Pending, Approved, Rejected hoặc Cancelled; bỏ trống để lấy tất cả trạng thái. " +
        "Trả về các đơn mới nhất trước, tối đa 20 đơn, gồm mã nội bộ, loại nghỉ, khoảng ngày, số ngày, lý do và trạng thái để Agent nhận diện đúng đơn. " +
        "Không suy luận tổng số đơn từ số lượng kết quả trả về. Chỉ đọc dữ liệu, không sửa hoặc hủy đơn.")]
    public Task<string> GetMyLeaveRequests(
        [Description("Lọc theo Pending, Approved, Rejected hoặc Cancelled; để trống để lấy mọi trạng thái.")] string? status = null,
        [Description("Số đơn tối đa cần lấy, từ 1 đến 20; mặc định 10.")] int limit = 10,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetMyLeaveRequestsAsync(status, limit, cancellationToken);

    [McpServerTool(Name = "propose_cancel_leave_request")]
    [Description(
        "Chuẩn bị đề xuất hủy một đơn nghỉ của chính nhân viên đang đăng nhập. " +
        "Bắt buộc dùng ID nhận từ get_my_leave_requests và xác minh lại thông tin/trạng thái đơn với Leave Service. " +
        "Chỉ đơn Pending mới được đề xuất hủy. Công cụ chỉ tạo đề xuất chờ xác nhận, không hủy đơn; người dùng phải bấm nút xác nhận trên thẻ.") ]
    public Task<string> ProposeCancelLeaveRequest(
        [Description("ID nội bộ của đúng đơn nghỉ lấy từ kết quả get_my_leave_requests; không tự tạo ID.")] string leaveRequestId,
        [Description("Lý do hủy nếu người dùng cung cấp; có thể bỏ trống.")] string? note = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.ProposeCancelLeaveRequestAsync(leaveRequestId, note, cancellationToken);

    [McpServerTool(Name = "get_my_balances")]
    [Description("Đọc số dư của các loại nghỉ có quota theo chính sách HR, bao gồm nghỉ ốm (SICK) nếu HR có cấu hình. Khi hỏi số ngày còn lại của SICK/ANNUAL, phải dùng kết quả thực tế; không suy luận SICK không có quota. UNPAID không trừ số dư. Bỏ qua year nếu người dùng hỏi năm nay hoặc không nêu năm. status=no_data nghĩa là chưa có dữ liệu, không đồng nghĩa số dư bằng 0.")]
    public Task<string> GetMyBalances(
        [Description("Năm cụ thể cần tra cứu; để trống để dùng năm hiện tại")] int? year = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetMyBalancesSummaryAsync(year, cancellationToken);

    [McpServerTool(Name = "check_working_day_calendar")]
    [Description(
        "Tra cứu ngày làm việc theo lịch HR cho một ngày hoặc khoảng ngày cụ thể, kể cả ngày trong quá khứ. " +
        "Chỉ dùng khi người dùng hỏi ngày nào là ngày làm việc/ngày nghỉ hoặc muốn kiểm tra lịch; không dùng để kiểm tra điều kiện tạo đơn. " +
        "Bắt buộc truyền ngày bắt đầu và ngày kết thúc riêng biệt theo định dạng ISO yyyy-MM-dd. " +
        "Kết quả vẫn hợp lệ khi khoảng ngày có 0 ngày làm việc: trả workingDays=0 cùng các ngày không làm việc và đơn nghỉ trùng nếu có. " +
        "Công cụ chỉ đọc ngày lễ HR, ngày làm việc và đơn nghỉ trùng; không tạo hoặc thay đổi đơn nghỉ.")]
    public Task<string> CheckWorkingDayCalendar(
        [Description("Một ngày bắt đầu duy nhất theo định dạng yyyy-MM-dd. Cho phép ngày đã qua.")] string startDate,
        [Description("Một ngày kết thúc duy nhất theo định dạng yyyy-MM-dd; có thể trùng ngày bắt đầu.")] string endDate,
        CancellationToken cancellationToken = default) =>
        downstreamClient.CheckWorkingDayCalendarAsync(startDate, endDate, cancellationToken);

    [McpServerTool(Name = "check_my_leave_window")]
    [Description(
        "Kiểm tra khoảng nghỉ của chính nhân viên đang đăng nhập trước khi chuẩn bị đề xuất. " +
        "Bắt buộc truyền startDate và chọn đúng một trong workingDays (khi người dùng nêu số ngày nghỉ) hoặc endDate (khi người dùng nêu ngày kết thúc). " +
        "Leave Service tính ngày kết thúc theo ngày làm việc và ngày lễ HR nếu nhận workingDays; nếu nhận endDate thì kiểm tra khoảng ngày đã nêu. " +
        "Trả về endDate đã chuẩn hóa, số ngày làm việc theo từng năm, ngày làm việc quay lại và các đơn đang chờ/đã duyệt bị trùng. " +
        "Công cụ chỉ đọc dữ liệu, không tạo hoặc thay đổi đơn nghỉ.")]
    public Task<string> CheckMyLeaveWindow(
        [Description("Một ngày ISO yyyy-MM-dd duy nhất; Agent phải chuẩn hóa ngày tự nhiên dựa trên get_today trước khi gọi tool.")] string startDate,
        [Description("Số ngày làm việc người dùng muốn nghỉ; chỉ truyền khi người dùng nêu thời lượng thay vì ngày kết thúc.")] int? workingDays = null,
        [Description("Một ngày ISO yyyy-MM-dd duy nhất. Chỉ truyền khi người dùng nêu ngày kết thúc; không truyền khi dùng workingDays.")] string? endDate = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.CheckMyLeaveWindowAsync(startDate, workingDays, endDate, cancellationToken);

    [McpServerTool(Name = "propose_create_leave_request")]
    [Description(
        "Chuẩn bị đề xuất nghỉ phép khi đã xác định được loại nghỉ, ngày bắt đầu, số ngày làm việc hoặc ngày kết thúc và lý do từ toàn bộ hội thoại. " +
        "Suy luận loại nghỉ từ ngữ cảnh/lý do khi đủ rõ (ví dụ nghỉ vì ốm là SICK); hỏi lại chỉ khi loại nghỉ còn mơ hồ. " +
        "Truyền mã loại nghỉ chuẩn ANNUAL, SICK hoặc UNPAID; không truyền tên hiển thị. Chọn đúng một: workingDays khi người dùng nêu số ngày làm việc, hoặc endDate khi người dùng nêu ngày kết thúc. " +
        "Công cụ tự kiểm tra lịch HR, ngày làm việc, đơn trùng, số dư và quy tắc nghiệp vụ; không cần gọi check_my_leave_window trước. " +
        "Công cụ chỉ tạo đề xuất chờ xác nhận, KHÔNG tạo đơn nghỉ thật. Người dùng phải xác nhận bằng nút trên thẻ.")]
    public Task<string> ProposeCreateLeaveRequest(
        [Description("Mã loại nghỉ chuẩn: ANNUAL, SICK hoặc UNPAID.")] string leaveTypeCode,
        [Description("Ngày bắt đầu theo định dạng ISO yyyy-MM-dd.")] string startDate,
        [Description("Lý do nghỉ do người dùng cung cấp.")] string reason,
        [Description("Số ngày làm việc người dùng muốn nghỉ; chỉ truyền khi người dùng nêu thời lượng thay vì ngày kết thúc.")] int? workingDays = null,
        [Description("Ngày kết thúc theo định dạng ISO yyyy-MM-dd; chỉ truyền khi người dùng nêu ngày kết thúc, không truyền cùng workingDays.")] string? endDate = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.ProposeCreateLeaveActionAsync(
            leaveTypeCode,
            startDate,
            workingDays,
            endDate,
            reason,
            cancellationToken);
}
