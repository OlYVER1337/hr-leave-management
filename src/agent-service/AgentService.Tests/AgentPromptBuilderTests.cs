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
}
