using AgentService.Api.Services;

namespace AgentService.Tests;

public sealed class AgentToolResultParserTests
{
    [Fact]
    public void TryFormatLeaveRequestSummaryResult_ShowsAllFourRequestStatuses()
    {
        const string result = """
            {
              "status":"ok",
              "readScope":"All",
              "decisionScope":"All",
              "total":15,
              "pending":2,
              "approved":4,
              "rejected":6,
              "cancelled":3,
              "pendingEmployeeCount":2,
              "approvedEmployeeCount":2,
              "rejectedEmployeeCount":1,
              "cancelledEmployeeCount":3,
              "totalEmployeeCount":3
            }
            """;

        var formatted = AgentToolResultParser.TryFormatLeaveRequestSummaryResult(result, out var text);

        Assert.True(formatted);
        Assert.Contains("- Đơn đang chờ duyệt: 2", text);
        Assert.Contains("- Đơn đã duyệt: 4", text);
        Assert.Contains("- Đơn đã từ chối: 6", text);
        Assert.Contains("- Đơn đã hủy: 3", text);
    }

    [Theory]
    [InlineData("Rejected", 6, "Đơn đã từ chối")]
    [InlineData("Cancelled", 3, "Đơn đã hủy")]
    public void TryFormatLeaveRequestSummaryResult_UsesRequestedStatusCount(
        string status,
        int expectedCount,
        string expectedLabel)
    {
        var result = $$"""
            {
              "status":"ok",
              "readScope":"All",
              "decisionScope":"All",
              "statusFilter":"{{status}}",
              "total":15,
              "pending":2,
              "approved":4,
              "rejected":6,
              "cancelled":3,
              "pendingEmployeeCount":2,
              "approvedEmployeeCount":2,
              "rejectedEmployeeCount":1,
              "cancelledEmployeeCount":3,
              "totalEmployeeCount":3
            }
            """;

        var formatted = AgentToolResultParser.TryFormatLeaveRequestSummaryResult(result, out var text);

        Assert.True(formatted);
        Assert.Contains($"{expectedLabel}: {expectedCount}", text);
        Assert.DoesNotContain($"{expectedLabel}: 15", text);
    }
}
