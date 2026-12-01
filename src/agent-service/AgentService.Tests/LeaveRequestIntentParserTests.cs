using AgentService.Api.Services;
using AgentService.Application;

namespace AgentService.Tests;

public sealed class LeaveRequestIntentParserTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    [Theory]
    [InlineData("lí do là bị ốm", "bị ốm")]
    [InlineData("lý do nghỉ là bị bệnh", "bị bệnh")]
    [InlineData("ly do: kham benh", "kham benh")]
    public void Parse_ExtractsVietnameseReason(string reasonMessage, string expectedReason)
    {
        var messages = new AgentChatMessage[]
        {
            new("user", "Hướng dẫn tôi tạo đơn nghỉ phép"),
            new("assistant", "Vui lòng cung cấp tên loại nghỉ phép, ngày bắt đầu, ngày kết thúc và lý do nghỉ."),
            new("user", $"nghỉ phép năm, bắt đầu từ mai đến ngày 12/12, {reasonMessage}")
        };

        Assert.True(LeaveRequestIntentParser.ShouldHandle(messages));

        var draft = LeaveRequestIntentParser.Parse(messages, Today);

        Assert.NotNull(draft);
        Assert.Equal("ANNUAL", draft.LeaveTypeCode);
        Assert.Equal(new DateOnly(2026, 12, 2), draft.StartDate);
        Assert.Equal(new DateOnly(2026, 12, 12), draft.EndDate);
        Assert.Equal(expectedReason, draft.Reason);
    }
}
