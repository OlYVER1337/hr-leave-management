using AgentService.Api.Services;
using Xunit;

namespace AgentService.Tests;

public sealed class AgentPromptBuilderTests
{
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
}
