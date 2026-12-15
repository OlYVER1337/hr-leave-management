using System.ComponentModel;
using AgentService.Application;
using ModelContextProtocol.Server;

namespace AgentService.Api.Services;

[McpServerToolType]
public sealed class LeaveAgentTools(AgentDownstreamClient downstreamClient)
{
    [McpServerTool(Name = "get_hr_holidays")]
    [Description("Tra cứu ngày lễ HR trong khoảng ISO tối đa 366 ngày. Chỉ đọc dữ liệu.")]
    public Task<string> GetHrHolidays(
        [Description("Ngày bắt đầu theo định dạng yyyy-MM-dd.")] string fromDate,
        [Description("Ngày kết thúc theo định dạng yyyy-MM-dd.")] string toDate,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetHrHolidaysAsync(fromDate, toDate, cancellationToken);

    [McpServerTool(Name = "get_leave_policies")]
    [Description("Tra cứu chính sách nghỉ theo năm. Bỏ trống year để dùng năm hiện tại; chỉ đọc dữ liệu.")]
    public Task<string> GetLeavePolicies(
        [Description("Năm cần tra cứu; để trống để dùng năm hiện tại.")] int? year = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetLeavePoliciesAsync(year, cancellationToken);

    [McpServerTool(Name = "get_my_leave_calendar")]
    [Description("Tra cứu lịch nghỉ của chính người dùng trong khoảng ISO tối đa 62 ngày; chỉ đọc dữ liệu.")]
    public Task<string> GetMyLeaveCalendar(
        [Description("Ngày bắt đầu theo định dạng yyyy-MM-dd.")] string fromDate,
        [Description("Ngày kết thúc theo định dạng yyyy-MM-dd.")] string toDate,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetMyLeaveCalendarAsync(fromDate, toDate, cancellationToken);

    [McpServerTool(Name = "get_pending_leave_approvals")]
    [Description("Lấy đơn Pending trong scope leaves.decide. Với yêu cầu duyệt đơn mới nhất, dùng propose_approve_latest_leave_request.")]
    public Task<string> GetPendingLeaveApprovals(
        [Description("Số đơn tối đa cần lấy, từ 1 đến 20; mặc định 10.")] int limit = 10,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetPendingLeaveApprovalsAsync(limit, cancellationToken);

    [McpServerTool(Name = "propose_approve_latest_leave_request")]
    [Description("Chuẩn bị duyệt đơn Pending mới nhất trong scope. Chỉ tạo thẻ xác nhận, không thực hiện duyệt.")]
    public Task<string> ProposeApproveLatestLeaveRequest(CancellationToken cancellationToken = default) =>
        downstreamClient.ProposeApproveLatestLeaveRequestAsync(cancellationToken);

    [McpServerTool(Name = "propose_leave_decision")]
    [Description("Chuẩn bị đề xuất duyệt hoặc từ chối một đơn đang chờ. Chỉ tạo thẻ xác nhận, không thực hiện quyết định.")]
    public Task<string> ProposeLeaveDecision(
        [Description("ID nội bộ của đúng đơn đang chờ duyệt lấy từ kết quả tra cứu trước đó.")] string leaveRequestId,
        [Description("Quyết định approve để duyệt hoặc reject để từ chối.")] AgentLeaveDecision decision,
        [Description("Ghi chú khi duyệt/từ chối nếu người dùng cung cấp; có thể bỏ trống.")] string? note = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.ProposeLeaveDecisionAsync(leaveRequestId, decision.ToString(), note, cancellationToken);

    [McpServerTool(Name = "get_employee_summary")]
    [Description("Thống kê nhân sự theo scope được cấp. Chỉ đọc dữ liệu; có thể lọc phòng ban, vai trò và trạng thái hoạt động.")]
    public Task<string> GetEmployeeSummary(
        [Description("Tên phòng ban cần thống kê, ví dụ HR hoặc IT; để trống nếu không lọc theo phòng ban.")] string? departmentName = null,
        [Description("Lọc theo vai trò nhân sự; để trống nếu không lọc vai trò.")] AgentEmployeeRole? role = null,
        [Description("Lọc theo trạng thái hoạt động; true là đang hoạt động, false là ngừng hoạt động.")] bool? isActive = null,
        [Description("Đặt true khi người dùng muốn liệt kê tất cả phòng ban và số lượng nhân viên từng phòng.")] bool groupByDepartment = false,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetEmployeeSummaryAsync(
            departmentName,
            role?.ToString(),
            isActive,
            groupByDepartment,
            cancellationToken);

    [McpServerTool(Name = "search_employee_information")]
    [Description("Tra cứu hồ sơ nhân viên trong scope employees.read Team/All. Nếu trùng tên, hỏi người dùng chọn mã; chỉ đọc dữ liệu.")]
    public Task<string> SearchEmployeeInformation(
        [Description("Họ tên hoặc mã nhân viên; nhập ít nhất 2 ký tự.")] string employeeQuery,
        CancellationToken cancellationToken = default) =>
        downstreamClient.SearchEmployeeInformationAsync(employeeQuery, cancellationToken);

    [McpServerTool(Name = "list_managed_employees")]
    [Description("Liệt kê nhân viên theo trang. Manager dùng directReportsOnly trong scope Team; HR dùng danh sách toàn hệ thống trong scope All. Dùng page để xem tiếp khi mayHaveMore=true; dùng search/role/isActive để lọc.")]
    public Task<string> ListManagedEmployees(
        [Description("Số nhân viên tối đa mỗi trang, từ 1 đến 20; mặc định 10.")] int limit = 10,
        [Description("Lọc nhân viên đang hoạt động hay ngừng hoạt động; để trống để lấy tất cả trạng thái.")] bool? isActive = null,
        [Description("Tên, họ hoặc mã nhân viên để lọc danh sách.")] string? search = null,
        [Description("Lọc vai trò HR, Manager hoặc Employee.")] AgentEmployeeRole? role = null,
        [Description("Số trang, bắt đầu từ 1; tăng dần để xem các nhân viên còn lại.")] int page = 1,
        CancellationToken cancellationToken = default) =>
        downstreamClient.ListManagedEmployeesAsync(
            limit,
            isActive,
            search,
            role?.ToString(),
            page,
            cancellationToken);

    [McpServerTool(Name = "search_employee_leave_requests")]
    [Description("Tìm nhân viên và tra cứu đơn nghỉ trong scope được cấp. recent=true lấy đơn gần đây; nếu trùng nhân viên, hỏi người dùng chọn mã.")]
    public Task<string> SearchEmployeeLeaveRequests(
        [Description("Họ tên hoặc mã nhân viên; nhập ít nhất 2 ký tự.")] string employeeQuery,
        [Description("Trạng thái đơn; để trống để lấy mọi trạng thái.")] AgentLeaveStatus? status = null,
        [Description("Mã loại nghỉ; để trống để lấy mọi loại.")] AgentLeaveTypeCode? leaveTypeCode = null,
        [Description("Ngày bắt đầu lọc theo yyyy-MM-dd; chỉ lấy đơn giao với ngày này trở đi.")] string? fromDate = null,
        [Description("Ngày kết thúc lọc theo yyyy-MM-dd; chỉ lấy đơn giao với ngày này trở về trước.")] string? toDate = null,
        [Description("Số đơn tối đa cần lấy, từ 1 đến 20; mặc định 10.")] int limit = 10,
        [Description("Đặt true khi người dùng yêu cầu đơn gần đây/mới nhất; khi đó có thể bỏ trống bộ lọc trạng thái, loại nghỉ và ngày.")] bool recent = false,
        CancellationToken cancellationToken = default) =>
        downstreamClient.SearchEmployeeLeaveRequestsAsync(
            employeeQuery,
            status?.ToString(),
            leaveTypeCode?.ToString(),
            fromDate,
            toDate,
            limit,
            cancellationToken,
            recent);

    [McpServerTool(Name = "get_leave_request_details")]
    [Description("Tra cứu chi tiết và lịch sử của một đơn bằng ID nội bộ đã được tìm thấy trước đó; chỉ đọc dữ liệu.")]
    public Task<string> GetLeaveRequestDetails(
        [Description("ID nội bộ của đơn nghỉ đã được trả về từ một kết quả tra cứu trước đó.")] string leaveRequestId,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetLeaveRequestDetailsAsync(leaveRequestId, cancellationToken);

    [McpServerTool(Name = "get_leave_request_summary")]
    [Description("Lấy thống kê đơn nghỉ và số nhân viên không trùng theo trạng thái. Có thể lọc khoảng ngày giao với đơn.")]
    public Task<string> GetLeaveRequestSummary(
        [Description("Ngày bắt đầu theo yyyy-MM-dd; chỉ lấy đơn có EndDate bằng hoặc sau ngày này. Để trống nếu không lọc ngày.")] string? fromDate = null,
        [Description("Ngày kết thúc theo yyyy-MM-dd; chỉ lấy đơn có StartDate bằng hoặc trước ngày này. Phải truyền cùng fromDate.")] string? toDate = null,
        [Description("Trạng thái cần thống kê; truyền khi người dùng hỏi riêng một trạng thái.")] AgentLeaveStatus? status = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetLeaveRequestSummaryAsync(
            fromDate,
            toDate,
            status?.ToString(),
            cancellationToken);

    [McpServerTool(Name = "get_my_leave_requests")]
    [Description("Tra cứu đơn nghỉ của chính người dùng. Có thể lọc trạng thái; tool chỉ đọc dữ liệu.")]
    public Task<string> GetMyLeaveRequests(
        [Description("Lọc theo trạng thái đơn; để trống để lấy mọi trạng thái.")] AgentLeaveStatus? status = null,
        [Description("Số đơn tối đa cần lấy, từ 1 đến 20; mặc định 10.")] int limit = 10,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetMyLeaveRequestsAsync(status?.ToString(), limit, cancellationToken);

    [McpServerTool(Name = "propose_cancel_leave_request")]
    [Description("Chuẩn bị hủy đơn Pending của chính người dùng bằng ID từ get_my_leave_requests. Chỉ tạo thẻ xác nhận, không hủy thật.")]
    public Task<string> ProposeCancelLeaveRequest(
        [Description("ID nội bộ của đúng đơn nghỉ lấy từ kết quả get_my_leave_requests; không tự tạo ID.")] string leaveRequestId,
        [Description("Lý do hủy nếu người dùng cung cấp; có thể bỏ trống.")] string? note = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.ProposeCancelLeaveRequestAsync(leaveRequestId, note, cancellationToken);

    [McpServerTool(Name = "get_my_balances")]
    [Description("Tra cứu số dư phép của chính người dùng theo năm. Bỏ trống year khi dùng năm hiện tại; status=no_data không bằng 0.")]
    public Task<string> GetMyBalances(
        [Description("Năm cụ thể cần tra cứu; để trống để dùng năm hiện tại")] int? year = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetMyBalancesSummaryAsync(year, cancellationToken);

    [McpServerTool(Name = "check_working_day_calendar")]
    [Description("Kiểm tra lịch làm việc và ngày lễ HR cho một ngày hoặc khoảng ngày ISO, kể cả ngày quá khứ; chỉ đọc dữ liệu.")]
    public Task<string> CheckWorkingDayCalendar(
        [Description("Một ngày bắt đầu duy nhất theo định dạng yyyy-MM-dd. Cho phép ngày đã qua.")] string startDate,
        [Description("Một ngày kết thúc duy nhất theo định dạng yyyy-MM-dd; có thể trùng ngày bắt đầu.")] string endDate,
        CancellationToken cancellationToken = default) =>
        downstreamClient.CheckWorkingDayCalendarAsync(startDate, endDate, cancellationToken);

    [McpServerTool(Name = "check_my_leave_window")]
    [Description("Kiểm tra khoảng nghỉ độc lập. Truyền workingDays hoặc endDate, không truyền đồng thời; chỉ đọc dữ liệu.")]
    public Task<string> CheckMyLeaveWindow(
        [Description("Một ngày ISO yyyy-MM-dd duy nhất; Agent chuẩn hóa ngày tự nhiên dựa trên ngày hiện tại được cung cấp trong hướng dẫn hệ thống.")] string startDate,
        [Description("Số ngày nghỉ tính theo ngày làm việc; chỉ truyền khi người dùng nêu thời lượng (ví dụ nghỉ 2 ngày) thay vì ngày kết thúc.")] int? workingDays = null,
        [Description("Một ngày ISO yyyy-MM-dd duy nhất. Chỉ truyền khi người dùng nêu ngày kết thúc; không truyền khi dùng workingDays.")] string? endDate = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.CheckMyLeaveWindowAsync(startDate, workingDays, endDate, cancellationToken);

    [McpServerTool(Name = "propose_create_leave_request")]
    [Description("Chuẩn bị đề xuất nghỉ, không tạo đơn thật. Chọn workingDays hoặc endDate, không truyền đồng thời cả hai.")]
    public Task<string> ProposeCreateLeaveRequest(
        [Description("Mã loại nghỉ.")] AgentLeaveTypeCode leaveTypeCode,
        [Description("Ngày bắt đầu theo định dạng ISO yyyy-MM-dd.")] string startDate,
        [Description("Lý do nghỉ do người dùng cung cấp.")] string reason,
        [Description("Số ngày làm việc người dùng muốn nghỉ; chỉ truyền khi người dùng nêu thời lượng thay vì ngày kết thúc.")] int? workingDays = null,
        [Description("Ngày kết thúc theo định dạng ISO yyyy-MM-dd; chỉ truyền khi người dùng nêu ngày kết thúc, không truyền cùng workingDays.")] string? endDate = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.ProposeCreateLeaveActionAsync(
            leaveTypeCode.ToString(),
            startDate,
            workingDays,
            endDate,
            reason,
            cancellationToken);
}
