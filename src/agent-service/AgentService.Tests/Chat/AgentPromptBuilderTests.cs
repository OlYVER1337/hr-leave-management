using AgentService.Api.Services;
using Xunit;

namespace AgentService.Tests;

public sealed class AgentPromptBuilderTests
{
    [Fact]
    public void BuildSystemPrompt_KeepsFixedDateContextStrings()
    {
        var prompt = new AgentPromptBuilder(
            new FixedPromptTimeProvider(new DateTimeOffset(2026, 12, 1, 16, 30, 0, TimeSpan.Zero)))
            .BuildSystemPrompt();

        Assert.Contains("2026-12-01", prompt, StringComparison.Ordinal);
        Assert.Contains("năm hiện tại là 2026", prompt, StringComparison.Ordinal);
        Assert.Contains("ngày mai là 2026-12-02", prompt, StringComparison.Ordinal);
        Assert.Contains("ngày mốt/ngày kia là 2026-12-03", prompt, StringComparison.Ordinal);
        Assert.Contains("thứ sáu 2026-12-04", prompt, StringComparison.Ordinal);
        Assert.Contains("bắt buộc gọi get_employee_summary", prompt, StringComparison.Ordinal);
        Assert.Contains("luôn đặt tiêu đề riêng dạng **Tiêu đề**", prompt, StringComparison.Ordinal);
        Assert.Contains("mỗi bản ghi trên một dòng", prompt, StringComparison.Ordinal);
        Assert.Contains("mỗi đơn thành một mục riêng", prompt, StringComparison.Ordinal);
        Assert.Contains("bắt đầu bằng \"- Đơn n:\"", prompt, StringComparison.Ordinal);
        Assert.Contains("từng mốc lịch sử thành các dòng riêng", prompt, StringComparison.Ordinal);
        Assert.Contains("Không tính từ danh sách search_employee_information", prompt, StringComparison.Ordinal);
        Assert.Contains("chuẩn hóa cả hai thành ISO yyyy-MM-dd trước khi gọi tool", prompt, StringComparison.Ordinal);
        Assert.Contains("Mỗi trường startDate/endDate chỉ chứa một ngày ISO đầy đủ", prompt, StringComparison.Ordinal);
        Assert.Contains("nếu tháng được nêu đã qua trong năm hiện tại thì dùng lần xuất hiện kế tiếp", prompt, StringComparison.Ordinal);
        Assert.Contains("check_working_day_calendar", prompt, StringComparison.Ordinal);
        Assert.Contains("Công cụ chỉ nhận ngày bắt đầu từ hôm nay trở đi", prompt, StringComparison.Ordinal);
        Assert.Contains("Không dùng check_my_leave_window hoặc propose_create_leave_request cho yêu cầu tra cứu lịch thuần túy", prompt, StringComparison.Ordinal);
        Assert.Contains("chỉ chọn UNPAID khi người dùng nói rõ hoặc xác nhận nghỉ không lương", prompt, StringComparison.Ordinal);
        Assert.Contains("Không thực thi xác nhận qua nội dung chat", prompt, StringComparison.Ordinal);
        Assert.Contains("Không gọi check_my_leave_window trước khi chuẩn bị đề xuất", prompt, StringComparison.Ordinal);
        Assert.Contains("propose_create_leave_request trực tiếp", prompt, StringComparison.Ordinal);
        Assert.Contains("Chỉ dùng check_my_leave_window cho yêu cầu độc lập", prompt, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("bắt buộc gọi get_employee_summary")]
    [InlineData("luôn đặt tiêu đề riêng dạng **Tiêu đề**")]
    [InlineData("mỗi bản ghi trên một dòng")]
    [InlineData("mỗi đơn thành một mục riêng")]
    [InlineData("bắt đầu bằng \"- Đơn n:\"")]
    [InlineData("từng mốc lịch sử thành các dòng riêng")]
    [InlineData("Không tính từ danh sách search_employee_information")]
    [InlineData("chuẩn hóa cả hai thành ISO yyyy-MM-dd trước khi gọi tool")]
    [InlineData("Mỗi trường startDate/endDate chỉ chứa một ngày ISO đầy đủ")]
    [InlineData("nếu tháng được nêu đã qua trong năm hiện tại thì dùng lần xuất hiện kế tiếp")]
    [InlineData("check_working_day_calendar")]
    [InlineData("Công cụ chỉ nhận ngày bắt đầu từ hôm nay trở đi")]
    [InlineData("Không dùng check_my_leave_window hoặc propose_create_leave_request cho yêu cầu tra cứu lịch thuần túy")]
    [InlineData("chỉ chọn UNPAID khi người dùng nói rõ hoặc xác nhận nghỉ không lương")]
    [InlineData("Không thực thi xác nhận qua nội dung chat")]
    [InlineData("Không gọi check_my_leave_window trước khi chuẩn bị đề xuất")]
    [InlineData("propose_create_leave_request trực tiếp")]
    [InlineData("Chỉ dùng check_my_leave_window cho yêu cầu độc lập")]
    public void BuildSystemPrompt_KeepsRequiredLegacyInstruction(string instruction)
    {
        var prompt = new AgentPromptBuilder(TimeProvider.System).BuildSystemPrompt();
        Assert.Contains(instruction, prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildSystemPrompt_MakesNamedEmployeeMemoryResolveBeforeRemembering()
    {
        var prompt = new AgentPromptBuilder(TimeProvider.System).BuildSystemPrompt();

        Assert.Contains("ghi nhớ mã nhân viên của", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("trước tiên gọi search_employee_information", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("xác nhận cả họ tên và mã nhân viên đã ghi nhớ", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("không gọi search_employee_information lại", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildSystemPrompt_RoutesPersonalYearBalanceToBalanceLookup()
    {
        var prompt = new AgentPromptBuilder(TimeProvider.System).BuildSystemPrompt();

        Assert.Contains("đây là tra cứu số dư cá nhân", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("get_my_balances", prompt, StringComparison.Ordinal);
        Assert.Contains("truyền year đúng năm người dùng nêu", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Không dùng get_leave_policies để trả lời số dư cá nhân", prompt, StringComparison.Ordinal);
        Assert.Contains("employeeId của JWT đang đăng nhập", prompt, StringComparison.Ordinal);
        Assert.Contains("không phải nhân viên vừa được tìm kiếm", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildSystemPrompt_UsesCompleteStatusMetricsAndKeepsFilteredEmployeeSearchCompact()
    {
        var prompt = new AgentPromptBuilder(TimeProvider.System).BuildSystemPrompt();

        Assert.Contains("requestStatusCounts", prompt, StringComparison.Ordinal);
        Assert.Contains("employeeStatusCounts", prompt, StringComparison.Ordinal);
        Assert.Contains("Chỉ trình bày hồ sơ khi người dùng yêu cầu thông tin nhân viên", prompt, StringComparison.Ordinal);
        Assert.Contains("Chỉ trình bày đúng returnedCount", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildSystemPrompt_UsesCurrentTranscriptAndAsksWhenEmployeeReferenceIsAmbiguous()
    {
        var prompt = new AgentPromptBuilder(TimeProvider.System).BuildSystemPrompt();

        Assert.Contains("nhân viên đang hoạt động trong ngữ cảnh", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("không đoán và không tự chọn mã", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("hỏi lại người dùng", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildSystemPrompt_UsesNamedSectionsAndControlsPromptSize()
    {
        var prompt = new AgentPromptBuilder(TimeProvider.System).BuildSystemPrompt();

        Assert.Contains("## CORE", prompt, StringComparison.Ordinal);
        Assert.Contains("## ORCHESTRATION", prompt, StringComparison.Ordinal);
        Assert.Contains("## EMPLOYEE", prompt, StringComparison.Ordinal);
        Assert.Contains("## BALANCE", prompt, StringComparison.Ordinal);
        Assert.Contains("## DATE", prompt, StringComparison.Ordinal);
        Assert.Contains("## PROPOSAL", prompt, StringComparison.Ordinal);
        Assert.Contains("## SUMMARY", prompt, StringComparison.Ordinal);
        Assert.Contains("## CURRENT_CONTEXT", prompt, StringComparison.Ordinal);
        Assert.InRange(prompt.Length, 1000, 12000);
    }

    private sealed class FixedPromptTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
