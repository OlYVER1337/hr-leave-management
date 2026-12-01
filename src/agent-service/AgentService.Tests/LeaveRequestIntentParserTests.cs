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
            new("assistant", "Để tạo đơn nghỉ, vui lòng cung cấp thông tin."),
            new("user", $"nghỉ phép năm, bắt đầu từ mai đến ngày 12/12, {reasonMessage}")
        };

        var draft = LeaveRequestIntentParser.Parse(messages, Today);

        Assert.NotNull(draft);
        Assert.Equal("ANNUAL", draft.LeaveTypeCode);
        Assert.Equal(new DateOnly(2026, 12, 2), draft.StartDate);
        Assert.Equal(new DateOnly(2026, 12, 12), draft.EndDate);
        Assert.Equal(expectedReason, draft.Reason);
    }
}
