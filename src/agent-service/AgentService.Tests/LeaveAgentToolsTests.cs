using System.Text.Json;
using AgentService.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace AgentService.Tests;

public sealed class LeaveAgentToolsTests
{
    [Fact]
    public void CalculateNumbers_ReturnsExactDecimalResult()
    {
        var tools = CreateTools();

        var result = tools.CalculateNumbers("add", 12.5m, 2.5m);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(15m, json.RootElement.GetProperty("result").GetDecimal());
    }

    [Fact]
    public void CalculateNumbers_ComparesWithoutRelyingOnModelArithmetic()
    {
        var tools = CreateTools();

        var result = tools.CalculateNumbers("compare", 0m, 0m);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("equal", json.RootElement.GetProperty("comparison").GetString());
    }

    [Fact]
    public void CalculateNumbers_ReturnsStructuredErrorsForInvalidOperations()
    {
        var tools = CreateTools();

        using var divideResult = JsonDocument.Parse(tools.CalculateNumbers("divide", 1m, 0m));
        using var unknownResult = JsonDocument.Parse(tools.CalculateNumbers("power", 2m, 3m));

        Assert.Equal("division_by_zero", divideResult.RootElement.GetProperty("code").GetString());
        Assert.Equal("unsupported_operation", unknownResult.RootElement.GetProperty("code").GetString());
    }

    private static LeaveAgentTools CreateTools()
    {
        var downstreamClient = new AgentDownstreamClient(
            new HttpContextAccessor(),
            Mock.Of<IHttpClientFactory>(),
            TimeProvider.System,
            NullLogger<AgentDownstreamClient>.Instance);
        return new LeaveAgentTools(downstreamClient);
    }
}
