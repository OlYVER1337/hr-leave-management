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

    [McpServerTool(Name = "get_hr_holidays")]
    [Description(
        "Tra cứu các ngày lễ đã được HR cấu hình trong một khoảng ngày tối đa 366 ngày. " +
        "Dùng ngày bắt đầu và ngày kết thúc ISO yyyy-MM-dd. " +
        "Kết quả đọc dữ liệu authoritative từ HR, chỉ mang ý nghĩa ngày nghỉ lễ trong lịch hệ thống.")]
    public Task<string> GetHrHolidays(
        [Description("Ngày bắt đầu theo định dạng yyyy-MM-dd.")] string fromDate,
        [Description("Ngày kết thúc theo định dạng yyyy-MM-dd.")] string toDate,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetHrHolidaysAsync(fromDate, toDate, cancellationToken);

    [McpServerTool(Name = "get_leave_policies")]
    [Description(
        "Tra cứu các phiên bản chính sách nghỉ của HR theo năm. " +
        "Bỏ trống year để dùng năm hiện tại. " +
        "Kết quả gồm loại nghỉ, số ngày/năm, ngày hiệu lực và lý do điều chỉnh; chỉ đọc dữ liệu.")]
    public Task<string> GetLeavePolicies(
        [Description("Năm cần tra cứu; để trống để dùng năm hiện tại.")] int? year = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetLeavePoliciesAsync(year, cancellationToken);

    [McpServerTool(Name = "get_my_leave_calendar")]
    [Description(
        "Tra cứu lịch nghỉ của chính người đang đăng nhập trong một khoảng ngày tối đa 62 ngày. " +
        "Dùng ngày bắt đầu và ngày kết thúc ISO yyyy-MM-dd. " +
        "Backend kiểm tra scope hiện tại; kết quả công cụ chỉ hiển thị các đơn của chính người dùng. " +
        "Chỉ đọc dữ liệu, không tạo hoặc thay đổi đơn nghỉ.")]
    public Task<string> GetMyLeaveCalendar(
        [Description("Ngày bắt đầu theo định dạng yyyy-MM-dd.")] string fromDate,
        [Description("Ngày kết thúc theo định dạng yyyy-MM-dd.")] string toDate,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetMyLeaveCalendarAsync(fromDate, toDate, cancellationToken);

    [McpServerTool(Name = "get_pending_leave_approvals")]
    [Description(
        "Tra cứu các đơn đang chờ duyệt trong phạm vi quyền leaves.decide:Team hoặc All của người đang đăng nhập. " +
        "Dùng khi người dùng hỏi danh sách đơn cần duyệt hoặc muốn xem inbox. Nếu yêu cầu duyệt đơn mới nhất mà không nêu nhân viên, dùng propose_approve_latest_leave_request thay vì tự chọn ID tại model. " +
        "Trả về tối đa 20 đơn mới nhất theo thứ tự mới nhất trước; khi người dùng yêu cầu duyệt đơn mới nhất, đơn đầu tiên là ứng viên mới nhất trong phạm vi quyền. Kết quả gồm người gửi, loại nghỉ, khoảng ngày, số ngày và lý do; mã đơn chỉ dùng nội bộ để gọi công cụ quyết định. " +
        "Chỉ đọc dữ liệu, không duyệt hoặc từ chối đơn.")]
    public Task<string> GetPendingLeaveApprovals(
        [Description("Số đơn tối đa cần lấy, từ 1 đến 20; mặc định 10.")] int limit = 10,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetPendingLeaveApprovalsAsync(limit, cancellationToken);

    [McpServerTool(Name = "propose_approve_latest_leave_request")]
    [Description(
        "Dùng khi Manager yêu cầu duyệt đơn nghỉ mới nhất nhưng không nêu nhân viên cụ thể. " +
        "Công cụ tự tra cứu inbox trong phạm vi leaves.decide, xác định đơn Pending mới nhất theo thời điểm tạo và kiểm tra lại quyền/trạng thái. " +
        "Chỉ chuẩn bị thẻ đề xuất duyệt, không thực thi quyết định; người dùng vẫn phải bấm nút xác nhận.") ]
    public Task<string> ProposeApproveLatestLeaveRequest(CancellationToken cancellationToken = default) =>
        downstreamClient.ProposeApproveLatestLeaveRequestAsync(cancellationToken);

    [McpServerTool(Name = "propose_leave_decision")]
    [Description(
        "Chuẩn bị đề xuất duyệt hoặc từ chối một đơn đang chờ trong phạm vi quyền của người dùng hiện tại. " +
        "Bắt buộc dùng ID từ get_pending_leave_approvals hoặc nguồn tra cứu hợp lệ và xác định đúng một đơn. " +
        "Quyết định chỉ nhận approve hoặc reject; có thể kèm ghi chú. " +
        "Công cụ xác minh lại đơn, người gửi, trạng thái và quyền; chỉ tạo thẻ chờ xác nhận, không thực hiện quyết định.")]
    public Task<string> ProposeLeaveDecision(
        [Description("ID nội bộ của đúng đơn đang chờ duyệt lấy từ kết quả tra cứu trước đó.")] string leaveRequestId,
        [Description("Quyết định approve để duyệt hoặc reject để từ chối.")] string decision,
        [Description("Ghi chú khi duyệt/từ chối nếu người dùng cung cấp; có thể bỏ trống.")] string? note = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.ProposeLeaveDecisionAsync(leaveRequestId, decision, note, cancellationToken);

    [McpServerTool(Name = "get_employee_summary")]
    [Description(
        "Thống kê nhân sự trong phạm vi employees.read Team hoặc All. " +
        "Không truyền bộ lọc để lấy tổng số nhân viên, đang hoạt động, ngừng hoạt động và quản lý đang hoạt động. " +
        "Truyền departmentName để đếm nhân viên của một phòng ban cụ thể; truyền groupByDepartment=true để lấy danh sách mọi phòng ban kèm số nhân viên từng phòng. " +
        "Có thể kết hợp role (HR, Manager hoặc Employee) và isActive để lọc thêm. " +
        "Số liệu phòng ban được tổng hợp trực tiếp trong HR Service theo đúng phạm vi Team/All; bao gồm cả phòng ban có 0 nhân viên. " +
        "Bộ lọc không mở rộng quyền. Chỉ đọc dữ liệu.")]
    public Task<string> GetEmployeeSummary(
        [Description("Tên phòng ban cần thống kê, ví dụ HR hoặc IT; để trống nếu không lọc theo phòng ban.")] string? departmentName = null,
        [Description("Lọc theo HR, Manager hoặc Employee; để trống nếu không lọc vai trò.")] string? role = null,
        [Description("Lọc theo trạng thái hoạt động; true là đang hoạt động, false là ngừng hoạt động.")] bool? isActive = null,
        [Description("Đặt true khi người dùng muốn liệt kê tất cả phòng ban và số lượng nhân viên từng phòng.")] bool groupByDepartment = false,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetEmployeeSummaryAsync(departmentName, role, isActive, groupByDepartment, cancellationToken);

    [McpServerTool(Name = "search_employee_information")]
    [Description(
        "Tra cứu hồ sơ nhân viên theo họ tên hoặc mã nhân viên. Chỉ dùng cho người có employees.read scope Team hoặc All; HR thường có All, Manager chỉ có Team nếu được cấp. Backend HR vẫn kiểm tra quyền và chỉ trả nhân viên trong phạm vi được phép. " +
        "Kết quả gồm mã, họ tên, email công việc, vai trò, ngày vào làm, trạng thái, phòng ban và quản lý trực tiếp. Không trả thông tin nhạy cảm như mật khẩu hoặc dữ liệu xác thực. " +
        "Nếu có nhiều nhân viên phù hợp, yêu cầu người dùng chọn theo mã; không tự chọn. Chỉ đọc dữ liệu.")]
    public Task<string> SearchEmployeeInformation(
        [Description("Họ tên hoặc mã nhân viên; nhập ít nhất 2 ký tự.")] string employeeQuery,
        CancellationToken cancellationToken = default) =>
        downstreamClient.SearchEmployeeInformationAsync(employeeQuery, cancellationToken);

    [McpServerTool(Name = "search_employee_leave_requests")]
    [Description(
        "Tìm nhân viên theo họ tên hoặc mã nhân viên rồi tra cứu các đơn nghỉ trong phạm vi quyền hiện tại. " +
        "“Đơn nghỉ phép/nghỉ phép” tương ứng ANNUAL; “đơn nghỉ ốm/nghỉ ốm” tương ứng SICK; “đơn nghỉ không lương” tương ứng UNPAID. Chỉ để trống leaveTypeCode khi người dùng yêu cầu rõ mọi loại hoặc dùng cụm chung “các đơn nghỉ”. " +
        "Thông thường cần ít nhất một bộ lọc: trạng thái Pending/Approved/Rejected/Cancelled, loại nghỉ ANNUAL/SICK/UNPAID hoặc khoảng ngày fromDate/toDate (phải truyền cả hai ngày). Ngoại lệ: khi người dùng yêu cầu rõ đơn gần đây/mới nhất, đặt recent=true và lấy tối đa 10 đơn mới nhất mà không cần bộ lọc khác. " +
        "Nếu chỉ nêu tên nhân viên mà không có bộ lọc hoặc yêu cầu gần đây/mới nhất, không gọi tool; hỏi họ chọn tiêu chí trước. Mặc định lấy 10 đơn; có thể tăng limit tối đa 20 khi người dùng yêu cầu liệt kê tất cả, tuyệt đối không tải toàn bộ danh sách. " +
        "Khi recent=true, kết quả gồm hồ sơ nhân viên và tối đa limit đơn gần đây; khi lọc theo trạng thái, loại nghỉ hoặc khoảng ngày, kết quả chỉ gồm danh sách đơn, không kèm hồ sơ nhân viên. Nếu người dùng cần cả hồ sơ và đơn gần đây, chỉ gọi tool này một lần, không gọi search_employee_information trùng lặp. " +
        "Kết quả gồm totalCount, mayHaveMore và thời điểm tạo nội bộ để phân biệt các đơn giống ngày/lý do; không hiển thị mã hoặc thời gian UTC cho người dùng. " +
        "employees.read và leaves.read Self/Team/All vẫn được backend kiểm tra; bộ lọc không mở rộng quyền. " +
        "Nếu có nhiều nhân viên phù hợp, trả danh sách tên/mã để hỏi người dùng chọn; không tự chọn. " +
        "ID đơn chỉ dùng nội bộ để gọi get_leave_request_details, không hiển thị cho người dùng.")]
    public Task<string> SearchEmployeeLeaveRequests(
        [Description("Họ tên hoặc mã nhân viên; nhập ít nhất 2 ký tự.")] string employeeQuery,
        [Description("Trạng thái Pending, Approved, Rejected hoặc Cancelled; để trống để lấy mọi trạng thái.")] string? status = null,
        [Description("Mã loại nghỉ ANNUAL, SICK hoặc UNPAID; để trống để lấy mọi loại.")] string? leaveTypeCode = null,
        [Description("Ngày bắt đầu lọc theo yyyy-MM-dd; chỉ lấy đơn giao với ngày này trở đi.")] string? fromDate = null,
        [Description("Ngày kết thúc lọc theo yyyy-MM-dd; chỉ lấy đơn giao với ngày này trở về trước.")] string? toDate = null,
        [Description("Số đơn tối đa cần lấy, từ 1 đến 20; mặc định 10.")] int limit = 10,
        [Description("Đặt true khi người dùng yêu cầu đơn gần đây/mới nhất; khi đó có thể bỏ trống bộ lọc trạng thái, loại nghỉ và ngày.")] bool recent = false,
        CancellationToken cancellationToken = default) =>
        downstreamClient.SearchEmployeeLeaveRequestsAsync(
            employeeQuery, status, leaveTypeCode, fromDate, toDate, limit, cancellationToken, recent);

    [McpServerTool(Name = "get_leave_request_details")]
    [Description(
        "Tra cứu chi tiết và lịch sử xử lý của một đơn nghỉ mà người dùng có quyền xem. " +
        "Dùng ID nội bộ lấy từ get_my_leave_requests, search_employee_leave_requests hoặc nguồn kết quả đáng tin cậy; không tự tạo ID. " +
        "Backend tự kiểm tra quyền Self/Team/All của người đang đăng nhập. " +
        "Kết quả gồm loại nghỉ, ngày, lý do, trạng thái và lịch sử tạo/duyệt/từ chối/hủy theo giờ Việt Nam. " +
        "Chỉ đọc dữ liệu, không thay đổi đơn nghỉ.")]
    public Task<string> GetLeaveRequestDetails(
        [Description("ID nội bộ của đơn nghỉ đã được trả về từ một kết quả tra cứu trước đó.")] string leaveRequestId,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetLeaveRequestDetailsAsync(leaveRequestId, cancellationToken);

    [McpServerTool(Name = "get_leave_request_summary")]
    [Description(
        "Tra cứu số liệu tổng hợp đơn nghỉ và số nhân viên duy nhất có đơn theo từng trạng thái trong phạm vi quyền hiện tại. " +
        "Kết quả phân biệt số đơn với số nhân viên (không trùng); khi người dùng hỏi số nhân viên, sử dụng các trường/count được gắn nhãn nhân viên, không dùng số đơn thay thế. " +
        "Backend yêu cầu leaves.decide scope Team hoặc All; tổng/đã duyệt/từ chối/đã hủy tuân theo leaves.read scope, đang chờ duyệt tuân theo leaves.decide scope. " +
        "Có thể truyền fromDate và toDate để chỉ thống kê các đơn có khoảng nghỉ giao với khoảng ngày, dựa trên StartDate/EndDate chứ không phải ngày tạo đơn. " +
        "Bắt buộc truyền cả hai ngày hoặc không truyền ngày nào; khoảng ngày tối đa 366 ngày. " +
        "Khi người dùng hỏi riêng trạng thái đã duyệt, đã hủy, đã từ chối hoặc đang chờ duyệt, bắt buộc truyền status lần lượt Approved, Cancelled, Rejected hoặc Pending. " +
        "Không được gọi không có status rồi suy ra số lượng theo trạng thái từ tổng số. Bộ lọc trạng thái và ngày được áp dụng đồng thời trong SQL.")]
    public Task<string> GetLeaveRequestSummary(
        [Description("Ngày bắt đầu theo yyyy-MM-dd; chỉ lấy đơn có EndDate bằng hoặc sau ngày này. Để trống nếu không lọc ngày.")] string? fromDate = null,
        [Description("Ngày kết thúc theo yyyy-MM-dd; chỉ lấy đơn có StartDate bằng hoặc trước ngày này. Phải truyền cùng fromDate.")] string? toDate = null,
        [Description("Trạng thái Pending, Approved, Rejected hoặc Cancelled; bắt buộc truyền khi người dùng hỏi riêng một trạng thái.")] string? status = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.GetLeaveRequestSummaryAsync(fromDate, toDate, status, cancellationToken);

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
        "Bắt buộc truyền startDate và chọn đúng một trong workingDays (khi người dùng chỉ nêu thời lượng, ví dụ 'nghỉ 2 ngày') hoặc endDate (khi người dùng nêu ngày kết thúc). " +
        "Nếu người dùng nói 'từ ngày X đến ngày Y', phải giữ nguyên X là startDate và Y là endDate; tuyệt đối không đổi thành workingDays hoặc tự kéo dài qua cuối tuần. " +
        "Leave Service tính ngày kết thúc theo ngày làm việc và ngày lễ HR nếu nhận workingDays; nếu nhận endDate thì kiểm tra nguyên khoảng ngày lịch đã nêu, kể cả cuối tuần/ngày lễ. " +
        "Trả về endDate đã chuẩn hóa, số ngày làm việc theo từng năm, ngày làm việc quay lại và các đơn đang chờ/đã duyệt bị trùng. " +
        "Công cụ chỉ đọc dữ liệu, không tạo hoặc thay đổi đơn nghỉ.")]
    public Task<string> CheckMyLeaveWindow(
        [Description("Một ngày ISO yyyy-MM-dd duy nhất; Agent phải chuẩn hóa ngày tự nhiên dựa trên get_today trước khi gọi tool.")] string startDate,
        [Description("Số ngày nghỉ tính theo ngày làm việc; chỉ truyền khi người dùng nêu thời lượng (ví dụ nghỉ 2 ngày) thay vì ngày kết thúc.")] int? workingDays = null,
        [Description("Một ngày ISO yyyy-MM-dd duy nhất. Chỉ truyền khi người dùng nêu ngày kết thúc; không truyền khi dùng workingDays.")] string? endDate = null,
        CancellationToken cancellationToken = default) =>
        downstreamClient.CheckMyLeaveWindowAsync(startDate, workingDays, endDate, cancellationToken);

    [McpServerTool(Name = "propose_create_leave_request")]
    [Description(
        "Chuẩn bị đề xuất nghỉ phép khi đã xác định được loại nghỉ, ngày bắt đầu, số ngày làm việc hoặc ngày kết thúc và lý do từ toàn bộ hội thoại. " +
        "Suy luận loại nghỉ từ ngữ cảnh/lý do khi đủ rõ (ví dụ nghỉ vì ốm là SICK); hỏi lại chỉ khi loại nghỉ còn mơ hồ. " +
        "Truyền mã loại nghỉ chuẩn ANNUAL, SICK hoặc UNPAID; không truyền tên hiển thị. Chọn đúng một: workingDays khi người dùng chỉ nêu thời lượng (ví dụ 'nghỉ 2 ngày'), hoặc endDate khi người dùng nêu ngày kết thúc. " +
        "Khi người dùng nói 'từ ngày X đến ngày Y', bắt buộc giữ nguyên hai ngày lịch này; không thay bằng số ngày làm việc, không tự mở rộng khoảng ngày qua cuối tuần/ngày lễ. " +
        "Công cụ tự kiểm tra lịch HR, ngày làm việc, đơn trùng, số dư và quy tắc nghiệp vụ; khoảng chỉ gồm ngày không làm việc sẽ bị từ chối; không cần gọi check_my_leave_window trước. " +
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
