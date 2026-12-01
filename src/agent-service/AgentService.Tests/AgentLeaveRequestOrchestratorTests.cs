using System.Net;
using System.Text;
using System.Text.Json;
using AgentService.Api.Services;
using AgentService.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentService.Tests;

public sealed class AgentLeaveRequestOrchestratorTests
{
    [Fact]
    public async Task TryHandleAsync_AsksOnlyForFieldsThatAreMissing()
    {
        var handler = new LeaveRequestHandler();
        var orchestrator = CreateOrchestrator(handler);
        var request = new AgentChatRequest(
        [
            new AgentChatMessage("user", "Hướng dẫn tôi tạo đơn nghỉ phép"),
            new AgentChatMessage(
                "assistant",
                "Vui lòng cung cấp tên loại nghỉ, ngày bắt đầu, ngày kết thúc và lý do."),
            new AgentChatMessage("user", "Nghỉ phép năm, bắt đầu từ mai.")
        ]);

        var response = await orchestrator.TryHandleAsync(request, CancellationToken.None);

        Assert.NotNull(response);
        Assert.Equal("completed", response.Status);
        Assert.Contains("ngày kết thúc", response.Text);
        Assert.Contains("lý do nghỉ", response.Text);
        Assert.DoesNotContain("loại nghỉ", response.Text);
        Assert.DoesNotContain("ngày bắt đầu", response.Text);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TryHandleAsync_CreatesAnnualLeaveProposalAndCountsWorkdaysFromHrCalendar()
    {
        var handler = new LeaveRequestHandler();
        var orchestrator = CreateOrchestrator(handler);
        var request = new AgentChatRequest(
        [
            new AgentChatMessage("user", "Hướng dẫn tôi tạo đơn nghỉ phép"),
            new AgentChatMessage(
                "assistant",
                "Vui lòng cung cấp tên loại nghỉ, ngày bắt đầu, ngày kết thúc và lý do."),
            new AgentChatMessage(
                "user",
                "Nghỉ phép năm, bắt đầu từ mai đến ngày 12/12, lí do là bị ốm.")
        ]);

        var response = await orchestrator.TryHandleAsync(request, CancellationToken.None);

        Assert.NotNull(response);
        Assert.Equal("awaiting_confirmation", response.Status);
        Assert.NotNull(response.PendingAction);
        Assert.Contains("Nghỉ phép năm", response.PendingAction.Summary);
        Assert.DoesNotContain("Nghỉ Nghỉ", response.PendingAction.Summary, StringComparison.Ordinal);
        Assert.Contains("2026-12-02", response.PendingAction.Summary);
        Assert.Contains("2026-12-12", response.PendingAction.Summary);
        Assert.Contains("7 ngày làm việc", response.PendingAction.Summary);
        Assert.Contains("bị ốm", response.PendingAction.Summary);
        Assert.Contains("xác nhận", response.Text);

        var proposal = Assert.Single(
            handler.Requests,
            item => item.Path == "/api/v1/agent-actions");
        Assert.Equal(HttpMethod.Post, proposal.Method);
        using var body = JsonDocument.Parse(proposal.Body!);
        Assert.Equal(1, body.RootElement.GetProperty("leaveTypeId").GetInt32());
        Assert.Equal("Nghỉ phép năm", body.RootElement.GetProperty("leaveTypeName").GetString());
        Assert.Equal("2026-12-02", body.RootElement.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-12", body.RootElement.GetProperty("endDate").GetString());
        Assert.Equal("bị ốm", body.RootElement.GetProperty("reason").GetString());

        var holidayRequest = Assert.Single(
            handler.Requests,
            item => item.Path.StartsWith("/api/v1/holidays?", StringComparison.Ordinal));
        Assert.Contains("authoritative=true", holidayRequest.Path);
    }

    [Fact]
    public async Task TryHandleAsync_UsesFreeTextAsReasonWhenAssistantAskedForIt()
    {
        var handler = new LeaveRequestHandler();
        var orchestrator = CreateOrchestrator(handler);
        var request = new AgentChatRequest(
        [
            new AgentChatMessage("user", "Tạo đơn nghỉ phép năm từ mai đến 12/12."),
            new AgentChatMessage("assistant", "Vui lòng nêu lý do nghỉ."),
            new AgentChatMessage("user", "Bị ốm")
        ]);

        var response = await orchestrator.TryHandleAsync(request, CancellationToken.None);

        Assert.NotNull(response);
        Assert.Equal("awaiting_confirmation", response.Status);
        Assert.NotNull(response.PendingAction);
        var proposal = Assert.Single(
            handler.Requests,
            item => item.Path == "/api/v1/agent-actions");
        using var body = JsonDocument.Parse(proposal.Body!);
        Assert.Equal("Bị ốm", body.RootElement.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task TryHandleAsync_ReturnsSpecificBusinessErrorsInsteadOfAskingForConfirmation()
    {
        var handler = new LeaveRequestHandler(availableAnnualDays: 2);
        var orchestrator = CreateOrchestrator(handler);
        var request = new AgentChatRequest(
        [
            new AgentChatMessage("user", "Tạo đơn nghỉ phép năm từ mai đến 12/12, lý do bị ốm.")
        ]);

        var response = await orchestrator.TryHandleAsync(request, CancellationToken.None);

        Assert.NotNull(response);
        Assert.Equal("completed", response.Status);
        Assert.Contains("Số dư hiện tại không đủ", response.Text);
        Assert.Null(response.PendingAction);
        Assert.DoesNotContain("xác nhận", response.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TryHandleAsync_DoesNotTreatBalanceQuestionsAsLeaveCreation()
    {
        var handler = new LeaveRequestHandler();
        var orchestrator = CreateOrchestrator(handler);

        var response = await orchestrator.TryHandleAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Kiểm tra số dư phép năm nay")]),
            CancellationToken.None);

        Assert.Null(response);
        Assert.Empty(handler.Requests);
    }

    private static AgentLeaveRequestOrchestrator CreateOrchestrator(LeaveRequestHandler handler)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer agent-token";
        var httpContextAccessor = new HttpContextAccessor { HttpContext = context };
        var httpClientFactory = new LeaveRequestHttpClientFactory(handler);
        var downstreamClient = new AgentDownstreamClient(
            httpContextAccessor,
            httpClientFactory,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.FromHours(7))),
            NullLogger<AgentDownstreamClient>.Instance);
        return new AgentLeaveRequestOrchestrator(
            downstreamClient,
            NullLogger<AgentLeaveRequestOrchestrator>.Instance);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class LeaveRequestHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(handler, disposeHandler: false)
            {
                BaseAddress = new Uri("http://services.test")
            };
    }

    private sealed class LeaveRequestHandler(decimal availableAnnualDays = 12) : HttpMessageHandler
    {
        private static readonly string LeaveTypes =
            """[{"id":1,"code":"ANNUAL","name":"Nghỉ phép năm","isPaid":true,"deductsBalance":true,"isActive":true},{"id":2,"code":"SICK","name":"Nghỉ ốm","isPaid":true,"deductsBalance":true,"isActive":true}]""";
        private static readonly Guid PendingActionId =
            Guid.Parse("674faee8-c0c8-41d6-bc75-f427458c983d");

        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.PathAndQuery;
            var body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new RecordedRequest(request.Method, path, body));

            return request.RequestUri.AbsolutePath switch
            {
                "/api/v1/leave-types" => JsonResponse(LeaveTypes),
                "/api/v1/holidays" => JsonResponse("""[{"holidayDate":"2026-12-04"}]"""),
                "/api/v1/leave-balances/mine" => JsonResponse(
                    $$"""[{"leaveTypeId":1,"year":2026,"entitled":12,"used":0,"pending":0,"available":{{availableAnnualDays}}}]"""),
                "/api/v1/leave-requests/mine" => LeaveRequestsResponse(),
                "/api/v1/agent-actions" => JsonResponse(
                    $$"""{"id":"{{PendingActionId}}","actionType":"LEAVE_CREATE","summary":"Nghỉ phép năm từ 2026-12-02 đến 2026-12-12 (7 ngày làm việc). Lý do: bị ốm","status":"Pending","expiresAtUtc":"2026-12-01T01:05:00Z"}""",
                    HttpStatusCode.Created),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            };
        }

        private static HttpResponseMessage LeaveRequestsResponse()
        {
            var response = JsonResponse("[]");
            response.Headers.Add("X-Total-Count", "0");
            return response;
        }

        private static HttpResponseMessage JsonResponse(
            string content,
            HttpStatusCode statusCode = HttpStatusCode.OK) =>
            new(statusCode)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            };
    }

    private sealed record RecordedRequest(HttpMethod Method, string Path, string? Body);
}
