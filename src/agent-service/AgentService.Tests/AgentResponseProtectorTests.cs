using AgentService.Api.Services;

namespace AgentService.Tests;

public sealed class AgentResponseProtectorTests
{
    [Fact]
    public void Protect_MasksLeaveRequestGuidEvenWhenItHasAUserFacingLabel()
    {
        const string requestId = "65a2a04a-680c-459d-93b1-86b483b20b24";
        var response = $"1. Nghỉ ốm | Mã đơn nghỉ: {requestId} | 03/12/2026 – 10/12/2026 — Đã từ chối.";

        var protectedResponse = AgentResponseProtector.Protect(response);

        Assert.Contains("thông tin kỹ thuật nội bộ", protectedResponse);
        Assert.DoesNotContain(requestId, protectedResponse);
    }

    [Fact]
    public void Protect_StillMasksUnlabelledGuid()
    {
        const string requestId = "65a2a04a-680c-459d-93b1-86b483b20b24";

        var protectedResponse = AgentResponseProtector.Protect($"Mã đơn: {requestId}");

        Assert.Contains("thông tin kỹ thuật nội bộ", protectedResponse);
        Assert.DoesNotContain(requestId, protectedResponse);
    }
}
