using AgentService.Api.Services;
using AgentService.Application;

namespace AgentService.Tests;

public sealed class LeaveRequestIntentParserTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    [Fact]
    public void Parse_ExtractsAnnualLeaveDatesAndReasonFromFollowUp()
    {
        var messages = new AgentChatMessage[]
        {
            new("user", "Hướng dẫn tôi tạo đơn nghỉ phép"),
            new("assistant", "Để chuẩn bị đơn nghỉ, vui lòng cung cấp loại nghỉ, ngày bắt đầu và ngày kết thúc."),
            new("user", "nghỉ phép năm, bắt đầu từ mai đến ngày 12/12, lí do là bị ốm")
        };

        Assert.True(LeaveRequestIntentParser.ShouldHandle(messages));
        var draft = LeaveRequestIntentParser.Parse(messages, Today);

        Assert.NotNull(draft);
        Assert.Equal("ANNUAL", draft.LeaveTypeCode);
        Assert.Equal(new DateOnly(2026, 12, 2), draft.StartDate);
        Assert.Equal(new DateOnly(2026, 12, 12), draft.EndDate);
        Assert.Equal("bị ốm", draft.Reason);
    }

    [Fact]
    public void Parse_DoesNotTreatSickLeaveSelectionAsReason()
    {
        var messages = new AgentChatMessage[]
        {
            new("user", "Tạo đơn nghỉ"),
            new("assistant", "Để chuẩn bị đơn nghỉ, vui lòng cung cấp thông tin."),
            new("user", "nghỉ ốm")
        };

        var draft = LeaveRequestIntentParser.Parse(messages, Today);

        Assert.NotNull(draft);
        Assert.Equal("SICK", draft.LeaveTypeCode);
        Assert.Null(draft.Reason);
    }

    [Fact]
    public void ShouldHandle_DoesNotRestartCompletedFlowOnUnrelatedQuestion()
    {
        var messages = new AgentChatMessage[]
        {
            new("user", "Tạo đơn nghỉ"),
            new("assistant", "Để chuẩn bị đơn nghỉ, vui lòng cung cấp loại nghỉ."),
            new("user", "Nghỉ phép năm, từ mai đến 12/12, lý do là bị ốm"),
            new("assistant", "Đề xuất nghỉ phép đã được chuẩn bị. Vui lòng xác nhận."),
            new("user", "Thời tiết hôm nay thế nào?")
        };

        Assert.False(LeaveRequestIntentParser.ShouldHandle(messages));
    }
}
