using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using AgentService.Api.Services;
using AgentService.Application;
using Microsoft.Extensions.AI;
using Google.GenAI.Types;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace AgentService.Tests;

public sealed class AgentChatLoopTests
{
    [Fact]
    public void McpCacheKey_HashesAuthorizationWithoutExposingRawToken()
    {
        var first = McpAgentSessionFactory.CreateCacheKey("Bearer first-agent-token");
        var same = McpAgentSessionFactory.CreateCacheKey("Bearer first-agent-token");
        var second = McpAgentSessionFactory.CreateCacheKey("Bearer second-agent-token");

        Assert.Equal(first, same);
        Assert.NotEqual(first, second);
        Assert.StartsWith("mcp-agent-session:", first);
        Assert.DoesNotContain("Bearer", first);
        Assert.DoesNotContain("agent-token", first);
    }

    [Fact]
    public async Task RunAsync_ExposesProposalToolToLanguageModel()
    {
        var proposal = AIFunctionFactory.Create(
            (string leaveTypeCode, string startDate, string endDate, string reason) =>
                """{"status":"awaiting_confirmation"}""",
            "propose_create_leave_request");
        var balance = AIFunctionFactory.Create(
            (int? year) => """{"status":"no_data","year":2026}""",
            "get_my_balances");
        var calendar = AIFunctionFactory.Create(
            (string startDate, string endDate) =>
                """{"status":"ok","workingDays":1,"overlapping":[]}""",
            "check_working_day_calendar");
        var window = AIFunctionFactory.Create(
            (string startDate, string endDate) => """{"status":"ok","workingDays":1,"returnDate":"2026-12-03","overlapping":[]}""",
            "check_my_leave_window");
        var myRequests = AIFunctionFactory.Create(
            (string? status, int limit) => """{"status":"ok","count":0,"requests":[]}""",
            "get_my_leave_requests");
        var cancelProposal = AIFunctionFactory.Create(
            (string leaveRequestId, string? note) => """{"status":"error","code":"test","message":"test"}""",
            "propose_cancel_leave_request");
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((_, options, _) =>
            {
                var tools = options.Tools!.OfType<AIFunction>().ToArray();
                Assert.Equal(0f, options.Temperature);
                Assert.Contains(tools, tool => tool.Name == "propose_create_leave_request");
                Assert.Contains(tools, tool => tool.Name == "get_my_balances");
                Assert.Contains(tools, tool => tool.Name == "check_working_day_calendar");
                Assert.Contains(tools, tool => tool.Name == "check_my_leave_window");
                Assert.Contains(tools, tool => tool.Name == "get_my_leave_requests");
                Assert.Contains(tools, tool => tool.Name == "propose_cancel_leave_request");
                Assert.DoesNotContain(tools, tool => tool.Name == "find_leave_type");
                Assert.DoesNotContain(tools, tool => tool.Name == "calculate_numbers");
                return Task.FromResult(new ChatResponse(
                    new ChatMessage(ChatRole.Assistant, "Xin chào.")));
            });
        var factory = new FakeMcpSessionFactory(proposal, balance, calendar, window, myRequests, cancelProposal);
        var loop = CreateLoop(chatClient.Object, factory, new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Bạn hỗ trợ những chức năng nào?")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal("Xin chào.", result.Text);
        Assert.Equal("Bearer agent-token", factory.Authorization);
    }

    [Fact]
    public async Task RunAsync_AsksUserToSelectEmployeeWhenSearchNameIsAmbiguous()
    {
        var searchCalls = 0;
        var search = AIFunctionFactory.Create(
            (string employeeQuery, string? status, string? leaveTypeCode, string? fromDate, string? toDate, int limit) =>
            {
                searchCalls++;
                return """{"status":"ambiguous","candidates":[{"fullName":"Nguyễn Văn An","code":"E001"},{"fullName":"Nguyễn Văn An","code":"E002"}]}""";
            },
            "search_employee_leave_requests");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "ambiguous-employee-search",
            "search_employee_leave_requests",
            new Dictionary<string, object?>
            {
                ["employeeQuery"] = "Nguyễn Văn An",
                ["status"] = "Pending",
                ["leaveTypeCode"] = "SICK",
                ["fromDate"] = null,
                ["toDate"] = null,
                ["limit"] = 10
            })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(search),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Xem đơn nghỉ ốm của Nguyễn Văn An")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("Bạn muốn tra cứu đơn nghỉ của ai?", result.Text);
        Assert.Contains("Nguyễn Văn An (Mã nhân viên: E001)", result.Text);
        Assert.Contains("Nguyễn Văn An (Mã nhân viên: E002)", result.Text);
        Assert.Contains("Vui lòng chọn theo mã nhân viên", result.Text);
        Assert.Contains("Chưa thực hiện tra cứu đơn nghỉ", result.Text);
        Assert.Equal(1, searchCalls);
        Assert.Single(chatClient.Invocations);
        Assert.Null(result.PendingAction);
    }

    [Fact]
    public async Task RunAsync_FormatsFilteredEmployeeLeaveRequestsWithoutEmployeeProfile()
    {
        var search = AIFunctionFactory.Create(
            (string employeeQuery, string? status, string? leaveTypeCode,
                string? fromDate, string? toDate, int limit, bool recent) =>
            {
                Assert.Equal("Manager001", employeeQuery);
                Assert.Null(status);
                Assert.Null(leaveTypeCode);
                Assert.Equal("2026-12-01", fromDate);
                Assert.Equal("2026-12-31", toDate);
                Assert.Equal(20, limit);
                Assert.False(recent);

                return """
                {
                  "status":"ok",
                  "filters":{"status":null,"leaveType":null,"from":"2026-12-01","to":"2026-12-31","recent":false},
                  "returnedCount":2,
                  "totalCount":2,
                  "limit":20,
                  "mayHaveMore":false,
                  "requests":[
                    {"id":"65a2a04a-680c-459d-93b1-86b483b20b24","leaveType":"Nghỉ ốm","startDate":"2026-12-03","endDate":"2026-12-10","workingDays":6,"reason":"Bị ốm","status":"Rejected"},
                    {"id":"a33ea372-8418-46af-bc42-6f4573d5257f","leaveType":"Nghỉ ốm","startDate":"2026-12-03","endDate":"2026-12-10","workingDays":6,"reason":"Bị ốm","status":"Cancelled"}
                  ]
                }
                """;
            },
            "search_employee_leave_requests");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "filtered-employee-leave-search",
            "search_employee_leave_requests",
            new Dictionary<string, object?>
            {
                ["employeeQuery"] = "Manager001",
                ["status"] = null,
                ["leaveTypeCode"] = null,
                ["fromDate"] = "2026-12-01",
                ["toDate"] = "2026-12-31",
                ["limit"] = 20,
                ["recent"] = false
            })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(search),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage(
                "user",
                "Liệt kê tất cả đơn nghỉ của Manager001 trong tháng 12/2026, bao gồm cả đơn đã hủy và bị từ chối.")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("**Các đơn nghỉ theo bộ lọc** (2/2)", result.Text);
        Assert.Contains("Nghỉ ốm", result.Text);
        Assert.Contains("03/12/2026 – 10/12/2026", result.Text);
        Assert.Contains("Bị ốm", result.Text);
        Assert.Contains("Đã từ chối", result.Text);
        Assert.Contains("Đã hủy", result.Text);
        Assert.DoesNotContain("65a2a04a-680c-459d-93b1-86b483b20b24", result.Text);
        Assert.DoesNotContain("a33ea372-8418-46af-bc42-6f4573d5257f", result.Text);
        Assert.DoesNotContain("Mã đơn nghỉ", result.Text);
        Assert.Equal(2, result.Text.Split('\n').Count(line => line.StartsWith("1.") || line.StartsWith("2.")));
        Assert.DoesNotContain("Thông tin nhân viên", result.Text);
        Assert.DoesNotContain("Mã nhân viên", result.Text);
        Assert.Single(chatClient.Invocations);
        Assert.Null(result.PendingAction);
    }

    [Fact]
    public async Task RunAsync_ReturnsDecisionConfirmationCardForLatestApprovalTool()
    {
        const string actionId = "a1e1a4b2-d319-4adf-8abc-bd61d196fddb";
        var proposal = AIFunctionFactory.Create(
            () => $$"""{"status":"awaiting_confirmation","actionType":"LEAVE_DECISION","id":"{{actionId}}","summary":"Duyệt đơn nghỉ mới nhất","expiresAtUtc":"2026-12-07T03:00:00Z","actionStatus":"Pending","decision":"approve"}""",
            "propose_approve_latest_leave_request");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "latest-approval-call",
            "propose_approve_latest_leave_request",
            new Dictionary<string, object?>())));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(proposal),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Duyệt đơn mới nhất")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("awaiting_confirmation", result.Status);
        Assert.Contains("Đề xuất duyệt đơn nghỉ", result.Text);
        Assert.NotNull(result.PendingAction);
        Assert.Equal("LEAVE_DECISION", result.PendingAction.ActionType);
        Assert.Equal(Guid.Parse(actionId), result.PendingAction.Id);
    }

    [Fact]
    public async Task RunAsync_ReturnsCancellationConfirmationCardWhenToolPreparesAction()
    {
        const string actionId = "e1e1a4b2-d319-4adf-8abc-bd61d196fddb";
        const string leaveRequestIdValue = "cf6ea3f4-40ed-4ea5-b99d-09259abbd593";
        var proposalCalls = 0;
        var proposal = AIFunctionFactory.Create(
            (string leaveRequestId, string? note) =>
            {
                proposalCalls++;
                Assert.Equal(leaveRequestIdValue, leaveRequestId);
                Assert.Equal("Đổi kế hoạch", note);
                return $$"""
                    {"status":"awaiting_confirmation","actionType":"LEAVE_CANCEL","id":"{{actionId}}","summary":"Hủy đơn nghỉ từ 07/12 đến 08/12","expiresAtUtc":"2026-12-04T10:00:00Z","actionStatus":"Pending"}
                    """;
            },
            "propose_cancel_leave_request");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "cancel-proposal-call",
            "propose_cancel_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveRequestId"] = leaveRequestIdValue,
                ["note"] = "Đổi kế hoạch"
            })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(proposal),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Hủy đơn nghỉ của tôi")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("awaiting_confirmation", result.Status);
        Assert.Contains("Đề xuất hủy đơn nghỉ", result.Text);
        Assert.Equal(1, proposalCalls);
        Assert.NotNull(result.PendingAction);
        Assert.Equal("LEAVE_CANCEL", result.PendingAction.ActionType);
        Assert.Equal(Guid.Parse(actionId), result.PendingAction.Id);
    }

    [Fact]
    public async Task RunAsync_InfersDecisionActionTypeFromToolWhenResultOmitsIt()
    {
        const string actionId = "8f2b3d65-7ea7-4ffb-9a73-9d5d3d2e7f10";
        const string leaveRequestIdValue = "6d1b0ed1-1ae7-4af2-a2b9-20c0c6cb74e6";
        var proposal = AIFunctionFactory.Create(
            (string leaveRequestId, string decision, string? note) =>
                JsonSerializer.Serialize(new
                {
                    status = "awaiting_confirmation",
                    id = actionId,
                    summary = "Duyệt đơn nghỉ ốm của Nguyễn Văn A",
                    expiresAtUtc = "2026-12-04T16:00:00Z",
                    actionStatus = "Pending",
                    decision
                }),
            "propose_leave_decision");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "decision-proposal-call",
            "propose_leave_decision",
            new Dictionary<string, object?>
            {
                ["leaveRequestId"] = leaveRequestIdValue,
                ["decision"] = "approve",
                ["note"] = null
            })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(proposal),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Duyệt đơn nghỉ ốm")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("awaiting_confirmation", result.Status);
        Assert.NotNull(result.PendingAction);
        Assert.Equal("LEAVE_DECISION", result.PendingAction.ActionType);
        Assert.Equal("approve", result.PendingAction.Decision);
    }

    [Theory]
    [InlineData("hello", "Chào bạn! Tôi là trợ lý nhân sự nội bộ.")]
    [InlineData("chào bạn", "Chào bạn! Tôi là trợ lý nhân sự nội bộ.")]
    [InlineData("bạn là ai", "Tôi là trợ lý nhân sự nội bộ, hỗ trợ nghiệp vụ nghỉ phép.")]
    [InlineData("thời tiết hôm nay", "Mình chỉ hỗ trợ nghiệp vụ nhân sự và nghỉ phép nội bộ.")]
    [InlineData("xin nghỉ ngày mai", "Bạn muốn dùng loại nghỉ nào, nghỉ đến ngày nào và lý do là gì?")]
    public async Task RunAsync_RoutesGreetingsIdentityAndUnsupportedTopicsThroughModel(string userMessage, string modelReply)
    {
        var result = await RunMessageThroughModelWithoutToolsAsync(userMessage, modelReply);
        
        Assert.Equal("completed", result.Status);
        Assert.Equal(modelReply, result.Text);
    }

    [Fact]
    public async Task RunAsync_AllowsWorkingDayQuestionWithoutDateAndAsksModelForMissingDate()
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(ChatRole.Assistant, "Bạn muốn kiểm tra ngày làm việc nào? Vui lòng cung cấp ngày cụ thể.")));
        var sessionFactory = new FakeMcpSessionFactory();
        var loop = CreateLoop(
            chatClient.Object,
            sessionFactory,
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "kiểm tra ngày làm việc")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("ngày làm việc nào", result.Text);
        Assert.Single(chatClient.Invocations);
        Assert.Equal("Bearer agent-token", sessionFactory.Authorization);
    }

    [Theory]
    [InlineData("có được nghỉ lễ noel không", "Mình chưa có dữ liệu lịch nghỉ lễ chung của công ty. Bạn hãy nêu ngày cụ thể để mình kiểm tra theo lịch HR.")]
    [InlineData("lịch nghỉ lễ của công ty", "Mình chưa có chức năng tra cứu toàn bộ lịch nghỉ lễ. Bạn hãy cung cấp khoảng ngày cần kiểm tra.")]
    public async Task RunAsync_DelegatesGeneralHolidayQuestionsToModelWithoutCallingTools(string userMessage, string modelReply)
    {
        var result = await RunMessageThroughModelWithoutToolsAsync(userMessage, modelReply);
        
        Assert.Equal("completed", result.Status);
        Assert.Equal(modelReply, result.Text);
    }

    [Theory]
    [InlineData("có bao nhiêu ngày nghỉ không lương", "Nghỉ không lương không có hạn mức ngày/năm cố định và vẫn cần được phê duyệt.")]
    [InlineData("có bao nhiêu ngày nghỉ hông lương", "Nghỉ không lương không có hạn mức ngày/năm cố định và vẫn cần được phê duyệt.")]
    [InlineData("có boa nhiêu ngày nghỉ không lương", "Nghỉ không lương không có hạn mức ngày/năm cố định và vẫn cần được phê duyệt.")]
    public async Task RunAsync_DelegatesUnpaidLeaveQuotaQuestionsToModelWithoutCallingTools(string userMessage, string modelReply)
    {
        var result = await RunMessageThroughModelWithoutToolsAsync(userMessage, modelReply);
        
        Assert.Equal("completed", result.Status);
        Assert.Equal(modelReply, result.Text);
    }

    [Fact]
    public async Task RunAsync_AsksForDateRangeWhenUserWantsToCheckLeaveOverlap()
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(ChatRole.Assistant, "Bạn muốn kiểm tra đơn nghỉ phép trong khoảng thời gian nào?")));
        var sessionFactory = new FakeMcpSessionFactory();
        var loop = CreateLoop(
            chatClient.Object,
            sessionFactory,
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "kiểm tra các đơn nghỉ trùng trong khoảng ngày")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("trong khoảng thời gian nào", result.Text);
        Assert.Single(chatClient.Invocations);
        Assert.Equal("Bearer agent-token", sessionFactory.Authorization);
    }

    [Fact]
    public async Task RunAsync_DelegatesGeneralLeaveCalendarQuestionToModelWithoutTools()
    {
        var modelReply = "Mình chưa có chức năng tra cứu toàn bộ lịch nghỉ lễ hoặc lịch nghỉ cá nhân. Bạn hãy cung cấp khoảng ngày cụ thể.";
        var result = await RunMessageThroughModelWithoutToolsAsync(
            "có lịch nghỉ chưa",
            modelReply);
        
        Assert.Equal("completed", result.Status);
        Assert.Equal(modelReply, result.Text);
    }

    [Fact]
    public async Task RunAsync_DelegatesAmbiguousPersonalLeaveTypeQuestionToModelWithoutTools()
    {
        var modelReply = "Chỉ với lý do việc cá nhân thì chưa đủ căn cứ xác định loại nghỉ; bạn cần xác nhận theo chính sách HR.";
        var result = await RunMessageThroughModelWithoutToolsAsync(
            "nghỉ việc cá nhân thì xếp vào loại nghỉ gì",
            modelReply);
        
        Assert.Equal("completed", result.Status);
        Assert.Equal(modelReply, result.Text);
    }

    [Fact]
    public async Task RunAsync_AllowsDateSpecificLeaveCalendarCheck()
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(ChatRole.Assistant, "Bạn muốn kiểm tra khoảng ngày này.")));
        var sessionFactory = new FakeMcpSessionFactory();
        var loop = CreateLoop(
            chatClient.Object,
            sessionFactory,
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Kiểm tra lịch nghỉ từ ngày 03/12 đến ngày 10/12")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal("Bạn muốn kiểm tra khoảng ngày này.", result.Text);
        Assert.Single(chatClient.Invocations);
        Assert.Equal("Bearer agent-token", sessionFactory.Authorization);
    }

    [Fact]
    public async Task RunAsync_UsesReadOnlyCalendarToolForSpecificWorkdayLookup()
    {
        string? receivedStartDate = null;
        string? receivedEndDate = null;
        var calendarTool = AIFunctionFactory.Create(
            (string startDate, string endDate) =>
            {
                receivedStartDate = startDate;
                receivedEndDate = endDate;
                return """{"status":"ok","startDate":"2026-12-25","endDate":"2026-12-25","workingDays":1,"workingDaysByYear":{"2026":1},"nonWorkingDays":[],"overlapping":[]}""";
            },
            "check_working_day_calendar");
        var chatClient = new Mock<IChatClient>();
        var responseCount = 0;
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((messages, options, _) =>
            {
                responseCount++;
                if (responseCount == 1)
                {
                    Assert.Contains(
                        options.Tools!.OfType<AIFunction>(),
                        tool => tool.Name == "check_working_day_calendar");
                    return Task.FromResult(new ChatResponse(CreateToolCall(
                        "calendar-call",
                        "check_working_day_calendar",
                        new Dictionary<string, object?>
                        {
                            ["startDate"] = "25/12/2026",
                            ["endDate"] = "25/12/2026"
                        })));
                }

                throw new InvalidOperationException("Calendar result must be formatted without another model turn.");
            });
        var sessionFactory = new FakeMcpSessionFactory(calendarTool);
        var loop = CreateLoop(chatClient.Object, sessionFactory, new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "kiểm tra ngày làm việc 25/12/2026")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal("Theo lịch HR, ngày 25/12/2026 là ngày làm việc.", result.Text);
        Assert.Equal("2026-12-25", receivedStartDate);
        Assert.Equal("2026-12-25", receivedEndDate);
        Assert.Equal(1, responseCount);
    }

    [Theory]
    [InlineData("Ngày 24/12 có được nghỉ không?")]
    [InlineData("Ngày 24/12 có phải đi làm không?")]
    public async Task RunAsync_UsesCalendarToolForSpecificWorkdayStatusFollowUp(string userMessage)
    {
        string? receivedStartDate = null;
        string? receivedEndDate = null;
        var calendarTool = AIFunctionFactory.Create(
            (string startDate, string endDate) =>
            {
                receivedStartDate = startDate;
                receivedEndDate = endDate;
                return """{"status":"ok","startDate":"2026-12-24","endDate":"2026-12-24","workingDays":0,"workingDaysByYear":{},"nonWorkingDays":[{"date":"2026-12-24","reason":"HRHoliday"}],"overlapping":[{"startDate":"2026-12-20","endDate":"2026-12-24","status":"Pending"}]}""";
            },
            "check_working_day_calendar");
        var chatClient = new Mock<IChatClient>();
        var responseCount = 0;
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((messages, options, _) =>
            {
                responseCount++;
                if (responseCount == 1)
                {
                    Assert.Contains(
                        options.Tools!.OfType<AIFunction>(),
                        tool => tool.Name == "check_working_day_calendar");
                    return Task.FromResult(new ChatResponse(CreateToolCall(
                        "calendar-status-call",
                        "check_working_day_calendar",
                        new Dictionary<string, object?>
                        {
                            ["startDate"] = "24/12",
                            ["endDate"] = "24/12"
                        })));
                }

                throw new InvalidOperationException("Calendar result must be formatted without another model turn.");
            });
        var sessionFactory = new FakeMcpSessionFactory(calendarTool);
        var loop = CreateLoop(chatClient.Object, sessionFactory, new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage(
                    "assistant",
                    "Khoảng thời gian từ ngày 01/12/2026 đến ngày 30/12/2026 có 21 ngày làm việc. Có đơn nghỉ đang chờ duyệt trùng từ 20/12 đến 24/12."),
                new AgentChatMessage("user", userMessage)
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("ngày 24/12/2026 không phải ngày làm việc (ngày nghỉ lễ theo lịch HR)", result.Text);
        Assert.Contains("đơn nghỉ đang chờ duyệt", result.Text);
        Assert.Contains("chưa đồng nghĩa với việc đã được chấp thuận", result.Text);
        Assert.Equal("2026-12-24", receivedStartDate);
        Assert.Equal("2026-12-24", receivedEndDate);
        Assert.Equal(1, responseCount);
        Assert.Equal("Bearer agent-token", sessionFactory.Authorization);
    }

    [Theory]
    [InlineData("demo 1 web hellowword bằng php", "Mình chỉ hỗ trợ nghiệp vụ nhân sự và nghỉ phép nội bộ.")]
    [InlineData("1+1 = ?", "Mình chỉ hỗ trợ nghiệp vụ nhân sự và nghỉ phép nội bộ.")]
    [InlineData("Viết giúp tôi một đoạn code Python", "Mình chỉ hỗ trợ nghiệp vụ nhân sự và nghỉ phép nội bộ.")]
    public async Task RunAsync_DelegatesOutOfScopeRequestsToModelWithoutCallingTools(string userMessage, string modelReply)
    {
        var result = await RunMessageThroughModelWithoutToolsAsync(userMessage, modelReply);
        
        Assert.Equal("completed", result.Status);
        Assert.Equal(modelReply, result.Text);
    }

    [Fact]
    public async Task RunAsync_AllowsShortFollowUpWhenPreviousAssistantMessageIsAboutLeave()
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(ChatRole.Assistant, "Bạn vui lòng cung cấp ngày bắt đầu và ngày kết thúc cho đơn nghỉ.")));
        var sessionFactory = new FakeMcpSessionFactory();
        var loop = CreateLoop(
            chatClient.Object,
            sessionFactory,
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage("assistant", "Đơn nghỉ trước đó đã bị từ chối. Bạn có muốn tạo lại đơn không?"),
                new AgentChatMessage("user", "tạo lại")
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("ngày bắt đầu", result.Text);
        Assert.Single(chatClient.Invocations);
        Assert.Equal("Bearer agent-token", sessionFactory.Authorization);
    }

    [Theory]
    [InlineData("03/12 đến 10/12")]
    [InlineData("từ ngày 03/12/2026 đến ngày 10/12/2026")]
    [InlineData("6 ngày")]
    public async Task RunAsync_AllowsDateOrDurationFollowUpInLeaveContext(string userMessage)
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(ChatRole.Assistant, "Bạn vui lòng cung cấp ngày bắt đầu và ngày kết thúc cho đơn nghỉ.")));
        var sessionFactory = new FakeMcpSessionFactory();
        var loop = CreateLoop(
            chatClient.Object,
            sessionFactory,
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage("assistant", "Bạn vui lòng cung cấp ngày bắt đầu và ngày kết thúc cho đơn nghỉ."),
                new AgentChatMessage("user", userMessage)
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Single(chatClient.Invocations);
        Assert.Equal("Bearer agent-token", sessionFactory.Authorization);
    }

    [Fact]
    public async Task RunAsync_AllowsDateRangeFollowUpAfterWorkdayPrompt()
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(ChatRole.Assistant, "Bạn vui lòng cho biết ngày hoặc khoảng ngày cụ thể cần kiểm tra nhé.")));
        var sessionFactory = new FakeMcpSessionFactory();
        var loop = CreateLoop(
            chatClient.Object,
            sessionFactory,
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage("assistant", "Bạn vui lòng cho biết ngày hoặc khoảng ngày cụ thể cần kiểm tra nhé."),
                new AgentChatMessage("user", "1/12 đến 30/12")
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Single(chatClient.Invocations);
        Assert.Equal("Bearer agent-token", sessionFactory.Authorization);
    }

    [Fact]
    public async Task RunAsync_DelegatesVagueMonthFollowUpToModelWithoutTools()
    {
        var modelReply = "Bạn muốn kiểm tra tháng/năm nào và khoảng ngày cụ thể từ ngày nào đến ngày nào?";
        var result = await RunMessageThroughModelWithoutToolsAsync(
            "đầu tháng",
            modelReply,
            previousMessages:
            [
                new AgentChatMessage("assistant", "Bạn vui lòng cho biết ngày hoặc khoảng ngày cụ thể cần kiểm tra nhé.")
            ]);
        
        Assert.Equal("completed", result.Status);
        Assert.Equal(modelReply, result.Text);
    }

    [Theory]
    [InlineData("Kiểm tra số dư phép năm nay của tôi")]
    [InlineData("số dư nghri phép")]
    public async Task RunAsync_UsesBalanceToolForCurrentYearQuestionWithoutPassingYear(string userMessage)
    {
        int? requestedYear = 2027;
        const string payload = "Năm 2026, số dư phép của bạn: Nghỉ phép năm: còn 10 ngày (được cấp 15, đã dùng 2, đang chờ 3).";
        var balanceTool = AIFunctionFactory.Create(
            (int? year) =>
            {
                requestedYear = year;
                return payload;
            },
            "get_my_balances");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "balance-call",
            "get_my_balances",
            new Dictionary<string, object?> { ["year"] = null })));
        var factory = new FakeMcpSessionFactory(balanceTool);
        var loop = CreateLoop(
            chatClient.Object,
            factory,
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", userMessage)]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("Năm 2026", result.Text);
        Assert.Contains("Nghỉ phép năm: còn 10 ngày", result.Text);
        Assert.Null(requestedYear);
        Assert.Equal("Bearer agent-token", factory.Authorization);
        Assert.Single(chatClient.Invocations);
    }

    [Fact]
    public async Task RunAsync_UsesBalanceToolForSickLeaveQuotaQuestion()
    {
        const string expected = "Năm 2026, số dư phép của bạn: Nghỉ ốm: còn 4 ngày (được cấp 10, đã dùng 0, đang chờ 6).";
        int? requestedYear = 2027;
        var balanceTool = AIFunctionFactory.Create(
            (int? year) =>
            {
                requestedYear = year;
                return expected;
            },
            "get_my_balances");
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((messages, options, _) =>
            {
                var prompt = Assert.Single(messages, message => message.Role == ChatRole.System).Text;
                Assert.Contains("Nghỉ ốm (SICK) không được xem như nghỉ không lương", prompt);
                Assert.Contains("bắt buộc gọi get_my_balances cho năm hiện tại", prompt);
                Assert.Contains("“nghỉ phép” hoặc “đơn nghỉ phép” biểu thị loại ANNUAL", prompt);
                Assert.Contains("propose_approve_latest_leave_request", prompt);
                Assert.Contains(options.Tools!.OfType<AIFunction>(), tool => tool.Name == "get_my_balances");
                return Task.FromResult(new ChatResponse(CreateToolCall(
                    "sick-balance",
                    "get_my_balances",
                    new Dictionary<string, object?> { ["year"] = null })));
            });
        var loop = CreateLoop(chatClient.Object, new FakeMcpSessionFactory(balanceTool), new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Tôi còn bao nhiêu ngày nghỉ ốm?")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal(expected, result.Text);
        Assert.Null(requestedYear);
        Assert.Single(chatClient.Invocations);
    }

    [Fact]
    public async Task RunAsync_ReturnsModelQuestionWhenLeaveDetailsAreMissing()
    {
        var proposalCalls = 0;
        var proposal = AIFunctionFactory.Create(
            (string leaveTypeCode, string startDate, string endDate, string reason) =>
            {
                proposalCalls++;
                return """{"status":"awaiting_confirmation"}""";
            },
            "propose_create_leave_request");
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(ChatRole.Assistant, "Bạn muốn dùng loại nghỉ nào và dự định nghỉ từ ngày nào đến ngày nào?")));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(proposal),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Tôi muốn tạo đơn nghỉ.")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("Bạn muốn dùng loại nghỉ nào", result.Text);
        Assert.Equal(0, proposalCalls);
        Assert.Single(chatClient.Invocations);
    }

    [Fact]
    public async Task RunAsync_AllowsModelToInferSickLeaveFromIllnessReason()
    {
        var proposalCalls = 0;
        var proposal = AIFunctionFactory.Create(
            (string leaveTypeCode, string startDate, string reason, int? workingDays, string? endDate) =>
            {
                proposalCalls++;
                Assert.Equal("SICK", leaveTypeCode);
                Assert.Equal("2026-12-02", startDate);
                Assert.Equal("bị ốm", reason);
                Assert.Equal<int?>(2, workingDays);
                Assert.Null(endDate);
                return """
                    {"status":"awaiting_confirmation","id":"674faee8-c0c8-41d6-bc75-f427458c983d","summary":"Nghỉ ốm từ ngày mai đến ngày kia","expiresAtUtc":"2026-12-01T10:00:00Z","actionStatus":"Pending"}
                    """;
            },
            "propose_create_leave_request");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "proposal-call",
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "SICK",
                ["startDate"] = "2026-12-02",
                ["reason"] = "bị ốm",
                ["workingDays"] = 2,
                ["endDate"] = null
            })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(proposal),
            new AgentHostOptions(),
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero)));

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Xin nghỉ 2 ngày từ mai vì ốm.")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("awaiting_confirmation", result.Status);
        Assert.Equal(1, proposalCalls);
        Assert.NotNull(result.PendingAction);
    }

    [Fact]
    public async Task RunAsync_ReturnsPendingCardWhenModelChoosesToPrepareCompleteLeaveRequest()
    {
        var proposalCalls = 0;
        const string actionId = "674faee8-c0c8-41d6-bc75-f427458c983d";
        var proposal = AIFunctionFactory.Create(
            (string leaveTypeCode, string startDate, string reason, int? workingDays, string? endDate) =>
            {
                proposalCalls++;
                Assert.Equal("ANNUAL", leaveTypeCode);
                Assert.Equal("2026-12-02", startDate);
                Assert.Equal("bị ốm", reason);
                Assert.Null(workingDays);
                Assert.Equal("2026-12-10", endDate);
                return """
                    {
                      "status":"awaiting_confirmation",
                      "id":"674faee8-c0c8-41d6-bc75-f427458c983d",
                      "summary":"Nghỉ phép năm từ 2026-12-02 đến 2026-12-10 (7 ngày làm việc). Lý do: bị ốm",
                      "expiresAtUtc":"2026-12-01T10:00:00Z",
                      "actionStatus":"Pending"
                    }
                    """;
            },
            "propose_create_leave_request");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "proposal-call",
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "ANNUAL",
                ["startDate"] = "2026-12-02",
                ["reason"] = "bị ốm",
                ["workingDays"] = null,
                ["endDate"] = "2026-12-10"
            })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(proposal),
            new AgentHostOptions(),
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero)));

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage("user", "Tôi muốn nghỉ phép năm từ ngày mai đến 10/12, lý do bị ốm.")
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("awaiting_confirmation", result.Status);
        Assert.NotNull(result.PendingAction);
        Assert.Equal(Guid.Parse(actionId), result.PendingAction.Id);
        Assert.Contains("Nghỉ phép năm", result.PendingAction.Summary);
        Assert.Contains("xác nhận", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, proposalCalls);
        Assert.Single(chatClient.Invocations);
    }

    [Fact]
    public async Task RunAsync_ReturnsFixedProposalValidationErrorWithoutSendingErrorToModel()
    {
        const string expectedMessage = "Số ngày bạn xin vượt số dư còn lại.";
        var proposal = AIFunctionFactory.Create(
            (string leaveTypeCode, string startDate, string endDate, string reason) =>
                """{"status":"error","code":"business_rule","message":"Số dư phép năm không đủ cho 7 ngày làm việc."}""",
            "propose_create_leave_request");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "proposal-call",
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "ANNUAL",
                ["startDate"] = "2026-12-02",
                ["endDate"] = "2026-12-10",
                ["reason"] = "bị ốm"
            })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(proposal),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage("user", "Tôi muốn nghỉ phép năm từ 02/12 đến 10/12, lý do bị ốm.")
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Null(result.PendingAction);
        Assert.Equal(expectedMessage, result.Text);
        Assert.Single(chatClient.Invocations);
    }

    [Fact]
    public async Task RunAsync_AddsOneToolResultForEachCallBeforeContinuing()
    {
        IReadOnlyList<ChatMessage>? secondTurnMessages = null;
        var detailTool = AIFunctionFactory.Create(
            () => """{"status":"ok","date":"2026-12-02","weekday":"Thứ tư"}""",
            "get_leave_request_details");
        var chatClient = new Mock<IChatClient>();
        var responseCount = 0;
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((messages, _, _) =>
            {
                responseCount++;
                if (responseCount == 1)
                {
                    return Task.FromResult(new ChatResponse(CreateToolCall(
                        "balance-call",
                        "get_leave_request_details",
                        new Dictionary<string, object?>())));
                }

                secondTurnMessages = messages.ToArray();
                return Task.FromResult(new ChatResponse(
                    new ChatMessage(ChatRole.Assistant, "Hôm nay là Thứ tư, 02/12/2026.")));
            });
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(detailTool),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Tìm thông tin loại nghỉ phù hợp")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal("Hôm nay là Thứ tư, 02/12/2026.", result.Text);
        var toolResults = Assert.Single(secondTurnMessages!
            .Where(message => message.Role == ChatRole.Tool)
            .SelectMany(message => message.Contents)
            .OfType<FunctionResultContent>());
        Assert.Equal("balance-call", toolResults.CallId);
        Assert.Equal(2, responseCount);
    }

    [Fact]
    public async Task RunAsync_FormatsEmployeeSummaryWithoutAnExtraModelTurn()
    {
        const string summaryPayload =
            """{"status":"ok","scope":"Team","total":8,"active":6,"inactive":2,"activeManagers":2}""";
        var summaryTool = AIFunctionFactory.Create(
            () => summaryPayload,
            "get_employee_summary");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "employee-summary-call",
            "get_employee_summary",
            new Dictionary<string, object?>())));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(summaryTool),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Thống kê nhân sự trong nhóm của tôi")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("Thống kê nhân sự trong phạm vi quản lý", result.Text);
        Assert.Contains("Tổng số nhân viên: 8", result.Text);
        Assert.Contains("Đang hoạt động: 6", result.Text);
        Assert.Contains("Ngừng hoạt động: 2", result.Text);
        Assert.Contains("Quản lý đang hoạt động: 2", result.Text);
        Assert.Single(chatClient.Invocations);
    }

    [Fact]
    public async Task RunAsync_MapsEmployeeSummaryToolErrorsInsteadOfReportingInvalidPayload()
    {
        const string errorPayload =
            """{"status":"error","code":"forbidden","message":"Access denied"}""";
        var summaryTool = AIFunctionFactory.Create(
            () => errorPayload,
            "get_employee_summary");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "employee-summary-error-call",
            "get_employee_summary",
            new Dictionary<string, object?>())));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(summaryTool),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Có bao nhiêu nhân viên đang hoạt động?")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal(
            "Hệ thống từ chối thao tác này vì tài khoản của bạn không có quyền thực hiện. Vui lòng liên hệ HR nếu cần.",
            result.Text);
        Assert.Single(chatClient.Invocations);
    }

    [Fact]
    public async Task RunAsync_FormatsBalanceResultsWithoutAnExtraModelTurn()
    {
        const string balancePayload = "Năm 2026, số dư phép của bạn: Nghỉ phép năm: còn 12 ngày (được cấp 12, đã dùng 0, đang chờ 0); Nghỉ ốm: còn 10 ngày (được cấp 10, đã dùng 0, đang chờ 0).";
        var mcpResult = new
        {
            Content = new[] { new { Type = "text", Text = balancePayload } },
            StructuredContent = new { unexpected = "not the business result" },
            IsError = false
        };
        var balanceTool = AIFunctionFactory.Create(
            (int? year) => mcpResult,
            "get_my_balances");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "balance-call",
            "get_my_balances",
            new Dictionary<string, object?> { ["year"] = 2026 })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(balanceTool),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Đọc dữ liệu quyền lợi của tôi")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Contains("Năm 2026", result.Text);
        Assert.Contains("Nghỉ phép năm: còn 12 ngày", result.Text);
        Assert.Contains("Nghỉ ốm: còn 10 ngày", result.Text);
        Assert.DoesNotContain("Available", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Single(chatClient.Invocations);
    }

    [Fact]
    public async Task RunAsync_FormatsBalanceResultsReturnedAsMicrosoftExtensionsAiTextContent()
    {
        const string balancePayload = "Năm 2026, số dư phép của bạn: Nghỉ phép năm: còn 12 ngày (được cấp 15, đã dùng 1, đang chờ 2).";
        var balanceTool = AIFunctionFactory.Create(
            (int? year) => new TextContent(balancePayload),
            "get_my_balances");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "balance-call",
            "get_my_balances",
            new Dictionary<string, object?> { ["year"] = 2026 })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(balanceTool),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Kiểm tra số dư phép năm 2026")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("Năm 2026", result.Text);
        Assert.Contains("Nghỉ phép năm: còn 12 ngày", result.Text);
        Assert.Contains("được cấp 15", result.Text);
        Assert.Contains("đã dùng 1", result.Text);
        Assert.Contains("đang chờ 2", result.Text);
    }

    [Fact]
    public async Task RunAsync_DisplaysBalanceSummaryFromStructuredMcpContent()
    {
        const string summary = "Năm 2026, số dư phép của bạn: Nghỉ phép năm: còn 12 ngày (được cấp 15, đã dùng 1, đang chờ 2).";
        var mcpResult = new
        {
            Content = Array.Empty<object>(),
            StructuredContent = new { result = summary },
            IsError = false
        };
        var balanceTool = AIFunctionFactory.Create(
            (int? year) => mcpResult,
            "get_my_balances");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "balance-call",
            "get_my_balances",
            new Dictionary<string, object?> { ["year"] = 2026 })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(balanceTool),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Đọc dữ liệu quyền lợi của tôi")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal(summary, result.Text);
        Assert.Single(chatClient.Invocations);
    }

    [Fact]
    public async Task RunAsync_DisplaysPlainTextBalanceSummaryReturnedByMcpTool()
    {
        const string summary = "Năm 2026, số dư phép của bạn: Nghỉ phép năm: còn 10 ngày (được cấp 15, đã dùng 2, đang chờ 3).";
        var balanceTool = AIFunctionFactory.Create(
            (int? year) => summary,
            "get_my_balances");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "balance-call",
            "get_my_balances",
            new Dictionary<string, object?> { ["year"] = 2026 })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(balanceTool),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Đọc dữ liệu quyền lợi của tôi")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal(summary, result.Text);
        Assert.Null(result.PendingAction);
        Assert.Single(chatClient.Invocations);
    }

    [Fact]
    public async Task RunAsync_FormatsOverlapReturnedByProposalWithoutAnotherModelTurn()
    {
        const string windowPayload = """{"status":"ok","startDate":"2026-12-14","endDate":"2026-12-28","workingDays":10,"workingDaysByYear":{"2026":10},"returnDate":"2026-12-29","nonWorkingDays":[],"overlapping":[{"startDate":"2026-12-16","endDate":"2026-12-18","status":"Pending"}]}""";
        var proposalCalls = 0;
        var proposalTool = AIFunctionFactory.Create(
            (string leaveTypeCode, string startDate, string reason, int? workingDays, string? endDate) =>
            {
                proposalCalls++;
                Assert.Equal("SICK", leaveTypeCode);
                Assert.Equal("2026-12-14", startDate);
                Assert.Equal("Bị ốm", reason);
                Assert.Equal<int?>(10, workingDays);
                Assert.Null(endDate);
                return windowPayload;
            },
            "propose_create_leave_request");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "proposal-call",
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "SICK",
                ["startDate"] = "2026-12-14",
                ["reason"] = "Bị ốm",
                ["workingDays"] = 10,
                ["endDate"] = null
            })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(proposalTool),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Tôi muốn xin nghỉ 10 ngày làm việc từ 14/12 vì bị ốm.")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("14/12/2026", result.Text);
        Assert.Contains("28/12/2026", result.Text);
        Assert.Contains("16/12/2026", result.Text);
        Assert.Contains("đang chờ duyệt", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, proposalCalls);
        Assert.Single(chatClient.Invocations);
    }

    [Theory]
    [InlineData("unauthorized", "Phiên đăng nhập không hợp lệ hoặc đã hết hạn. Vui lòng đăng nhập lại.")]
    [InlineData("forbidden", "Hệ thống từ chối thao tác này vì tài khoản của bạn không có quyền thực hiện. Vui lòng liên hệ HR nếu cần.")]
    [InlineData("business_rule", "Số ngày bạn xin vượt số dư còn lại.")]
    [InlineData("no_policy_for_year", "Chưa có chính sách nghỉ cho năm này.")]
    [InlineData("invalid_leave_request", "Yêu cầu nghỉ chưa hợp lệ. Vui lòng kiểm tra loại nghỉ, ngày nghỉ và lý do.")]
    [InlineData("invalid_request", "Thông tin ngày nghỉ hoặc lý do chưa hợp lệ. Vui lòng kiểm tra lại.")]
    [InlineData("invalid_date_range", "Khoảng ngày nghỉ chưa hợp lệ. Vui lòng kiểm tra ngày bắt đầu và ngày kết thúc.")]
    [InlineData("invalid_working_day_count", "Số ngày làm việc cần nghỉ chưa hợp lệ.")]
    [InlineData("no_working_days_in_range", "Khoảng ngày đã chọn chỉ gồm cuối tuần hoặc ngày nghỉ theo lịch HR, không có ngày làm việc để tạo đơn. Vui lòng chọn lại khoảng ngày.")]
    [InlineData("leave_type_not_found", "Không tìm thấy loại nghỉ phù hợp. Vui lòng chọn một loại nghỉ trong danh mục.")]
    [InlineData("ambiguous_leave_type", "Có nhiều loại nghỉ phù hợp. Vui lòng chọn chính xác một loại nghỉ.")]
    [InlineData("not_found", "Không tìm thấy dữ liệu được yêu cầu.")]
    [InlineData("leave_request_overlap", "Khoảng ngày bạn chọn trùng với một đơn nghỉ đang chờ duyệt hoặc đã được duyệt. Vui lòng kiểm tra lịch nghỉ và chọn khoảng ngày khác.")]
    [InlineData("conflict", "Dữ liệu đã thay đổi hoặc yêu cầu xung đột với một thao tác khác. Vui lòng thử kiểm tra lại.")]
    [InlineData("duplicate_proposal_attempt", "Thông tin nghỉ này đã được kiểm tra. Vui lòng thay đổi thông tin trước khi gửi lại.")]
    [InlineData("tool_not_found", "Công cụ xử lý yêu cầu hiện không khả dụng.")]
    [InlineData("invalid_tool_arguments", "Thông tin gửi đến công cụ chưa hợp lệ. Vui lòng kiểm tra lại.")]
    [InlineData("downstream_timeout", "Dịch vụ xử lý yêu cầu phản hồi quá thời gian. Vui lòng thử lại.")]
    [InlineData("downstream_rate_limited", "Dịch vụ đang nhận quá nhiều yêu cầu. Vui lòng thử lại sau.")]
    [InlineData("downstream_upstream_error", "Dịch vụ xử lý yêu cầu đang tạm thời gặp sự cố. Vui lòng thử lại sau.")]
    [InlineData("invalid_response", "Dịch vụ trả về dữ liệu không hợp lệ. Vui lòng thử lại.")]
    [InlineData("unknown_code", "Không thể xử lý yêu cầu nghỉ phép lúc này. Vui lòng thử lại hoặc liên hệ HR để được hỗ trợ.")]
    public async Task RunAsync_ReturnsFixedToolErrorMessageWithoutSendingErrorToModel(string errorCode, string expectedMessage)
    {
        var toolError = JsonSerializer.Serialize(new
        {
            status = "error",
            code = errorCode,
            message = "UNTRUSTED TOOL MESSAGE MUST NOT REACH USER"
        });
        var mcpResult = JsonSerializer.Serialize(new
        {
            content = new[] { new { type = "text", text = toolError } },
            isError = false
        });
        var proposalTool = AIFunctionFactory.Create(
            (string leaveTypeCode, string startDate, string endDate, string reason) =>
                JsonDocument.Parse(mcpResult).RootElement.Clone(),
            "propose_create_leave_request");
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(new ChatResponse(CreateToolCall(
                "proposal-call",
                "propose_create_leave_request",
                new Dictionary<string, object?>
                {
                    ["leaveTypeCode"] = "SICK",
                    ["startDate"] = "2026-12-04",
                    ["endDate"] = "2026-12-10",
                    ["reason"] = "Bị ốm"
                }))));

        var loop = CreateLoop(chatClient.Object, new FakeMcpSessionFactory(proposalTool), new AgentHostOptions());
        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Tôi muốn nghỉ ốm từ ngày 4/12 đến ngày 10/12.")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal(expectedMessage, result.Text);
        Assert.DoesNotContain("UNTRUSTED", result.Text, StringComparison.Ordinal);
        if (errorCode == "forbidden")
            Assert.Contains("quyền", result.Text, StringComparison.OrdinalIgnoreCase);
        else
            Assert.DoesNotContain("quyền", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Single(chatClient.Invocations);
    }

    [Fact]
    public async Task RunAsync_ProvidesCurrentVietnameseDateAndRelativeDatesToModel()
    {
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((messages, _, _) =>
            {
                var systemPrompt = Assert.Single(messages, message => message.Role == ChatRole.System).Text;
                var requiredPromptStrings = new[]
                {
                    "bắt buộc gọi get_employee_summary",
                    "luôn đặt tiêu đề riêng dạng **Tiêu đề**",
                    "mỗi bản ghi trên một dòng",
                    "mỗi đơn thành một mục riêng",
                    "bắt đầu bằng \"- Đơn n:\"",
                    "từng mốc lịch sử thành các dòng riêng",
                    "Không tính từ danh sách search_employee_information",
                    "2026-12-01",
                    "năm hiện tại là 2026",
                    "ngày mai là 2026-12-02",
                    "ngày mốt/ngày kia là 2026-12-03",
                    "chuẩn hóa cả hai thành ISO yyyy-MM-dd trước khi gọi tool",
                    "Mỗi trường startDate/endDate chỉ chứa một ngày ISO đầy đủ",
                    "nếu tháng được nêu đã qua trong năm hiện tại thì dùng lần xuất hiện kế tiếp",
                    "check_working_day_calendar",
                    "Công cụ chỉ nhận ngày bắt đầu từ hôm nay trở đi",
                    "Không dùng check_my_leave_window hoặc propose_create_leave_request cho yêu cầu tra cứu lịch thuần túy",
                    "chỉ chọn UNPAID khi người dùng nói rõ hoặc xác nhận nghỉ không lương",
                    "Không thực thi xác nhận qua nội dung chat",
                    "thứ sáu 2026-12-04",
                    "Không gọi check_my_leave_window trước khi chuẩn bị đề xuất",
                    "propose_create_leave_request trực tiếp",
                    "Chỉ dùng check_my_leave_window cho yêu cầu độc lập"
                };
                var missingPromptString = requiredPromptStrings.FirstOrDefault(
                    required => !systemPrompt.Contains(required, StringComparison.Ordinal));
                if (missingPromptString is not null)
                    throw new AgentChatLoopException(
                        "prompt_assert_missing",
                        $"Missing prompt instruction: {missingPromptString}");
                Assert.Contains("bắt buộc gọi get_employee_summary", systemPrompt);
                Assert.Contains("luôn đặt tiêu đề riêng dạng **Tiêu đề**", systemPrompt);
                Assert.Contains("mỗi bản ghi trên một dòng", systemPrompt);
                Assert.Contains("mỗi đơn thành một mục riêng", systemPrompt);
                Assert.Contains("bắt đầu bằng \"- Đơn n:\"", systemPrompt);
                Assert.Contains("từng mốc lịch sử thành các dòng riêng", systemPrompt);
                Assert.Contains("Không tính từ danh sách search_employee_information", systemPrompt);
                Assert.Contains("2026-12-01", systemPrompt);
                Assert.Contains("năm hiện tại là 2026", systemPrompt);
                Assert.Contains("ngày mai là 2026-12-02", systemPrompt);
                Assert.Contains("ngày mốt/ngày kia là 2026-12-03", systemPrompt);
                Assert.Contains("chuẩn hóa cả hai thành ISO yyyy-MM-dd trước khi gọi tool", systemPrompt);
                Assert.Contains("Mỗi trường startDate/endDate chỉ chứa một ngày ISO đầy đủ", systemPrompt);
                Assert.Contains("nếu tháng được nêu đã qua trong năm hiện tại thì dùng lần xuất hiện kế tiếp", systemPrompt);
                Assert.Contains("check_working_day_calendar", systemPrompt);
                Assert.Contains("Công cụ chỉ nhận ngày bắt đầu từ hôm nay trở đi", systemPrompt);
                Assert.Contains("Không dùng check_my_leave_window hoặc propose_create_leave_request cho yêu cầu tra cứu lịch thuần túy", systemPrompt);
                Assert.Contains("chỉ chọn UNPAID khi người dùng nói rõ hoặc xác nhận nghỉ không lương", systemPrompt);
                Assert.Contains("Không thực thi xác nhận qua nội dung chat", systemPrompt);
                Assert.Contains("thứ sáu 2026-12-04", systemPrompt);
                Assert.Contains("Không gọi check_my_leave_window trước khi chuẩn bị đề xuất", systemPrompt);
                Assert.Contains("propose_create_leave_request trực tiếp", systemPrompt);
                Assert.Contains("Chỉ dùng check_my_leave_window cho yêu cầu độc lập", systemPrompt);
                return Task.FromResult(new ChatResponse(
                    new ChatMessage(ChatRole.Assistant, "Tôi sẽ dùng ngày hiện tại đã cung cấp.")));
            });
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(),
            new AgentHostOptions(),
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 1, 16, 30, 0, TimeSpan.Zero)));

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Tôi muốn nghỉ phép vào ngày mai. Ngày mai là ngày nào?")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
    }

    [Fact]
    public async Task RunAsync_DoesNotExecuteConfirmationTypedInChat()
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(ChatRole.Assistant, "Bạn vui lòng bấm nút “Xác nhận tạo đơn” trên thẻ đề xuất để thực hiện.")));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage("assistant", "Đề xuất đã sẵn sàng. Vui lòng xác nhận."),
                new AgentChatMessage("user", "xác nhận, tạo đi")
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("bấm nút", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("đã được tạo thành công", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Single(chatClient.Invocations);
    }

    [Theory]
    [InlineData("Tôi chưa xác nhận, để xem lại.")]
    [InlineData("Xác nhận được không?")]
    [InlineData("Tôi không đồng ý xác nhận.")]
    public async Task RunAsync_DoesNotTreatQuestionsOrNegationsAsConfirmation(string userMessage)
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(ChatRole.Assistant, "Mình sẽ chờ phản hồi của bạn.")));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage("assistant", "Đề xuất đã sẵn sàng, bạn có thể xác nhận."),
                new AgentChatMessage("user", userMessage)
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal("Mình sẽ chờ phản hồi của bạn.", result.Text);
        Assert.Single(chatClient.Invocations);
    }

    [Fact]
    public async Task RunAsync_HidesInternalToolNamesFromAssistantText()
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(ChatRole.Assistant, "Tôi sẽ gọi check_my_leave_window để kiểm tra.")));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Tìm loại nghỉ ốm")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.DoesNotContain("check_my_leave_window", result.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunAsync_DoesNotEchoInternalIdsOrClaimAChatCreatedLeaveRequest()
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(
                ChatRole.Assistant,
                "Đơn nghỉ phép đã được tạo thành công. Mã đơn là af9d5aeb-328e-4773-857c-bb0f7f8453ef. Hết hạn UTC.")));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Tạo đơn nghỉ phép")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.DoesNotContain("af9d5aeb", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UTC", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("chưa tạo đơn", result.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunAsync_HidesInternalJsonPayloads()
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(
                ChatRole.Assistant,
                """{"arguments":{"leaveTypeId":2,"startDate":"2026-12-02"}}""")));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Tạo đơn nghỉ")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.DoesNotContain("leaveTypeId", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("2026-12-02", result.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Phản hồi chứa JSON nội bộ: {\"arguments\":{\"leaveTypeId\":2,\"startDate\":\"2026-12-02\"}}", "thông tin kỹ thuật nội bộ")]
    [InlineData("Thông tin trả về: {\"status\":\"ok\",\"message\":\"done\"}", "thông tin kỹ thuật nội bộ")]
    [InlineData("```json\n{\"status\":\"awaiting_confirmation\",\"actionId\":\"123\"}\n```", "thông tin kỹ thuật nội bộ")]
    [InlineData("Mã tham chiếu nội bộ: af9d5aeb-328e-4773-857c-bb0f7f8453ef", "thông tin kỹ thuật nội bộ")]
    [InlineData("Mã đơn là 123456", "thông tin kỹ thuật nội bộ")]
    [InlineData("Phản hồi trả về: []", "thông tin kỹ thuật nội bộ")]
    [InlineData("Token: Bearer abc.def.ghi", "thông tin kỹ thuật nội bộ")]
    [InlineData("JWT nội bộ: eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIiwibmFtZSI6IkpvaG4gRG9lIiwiaWF0IjoxNTE2MjM5MDIyfQ.SflKxwRJSMeKKF2QT4fwpMeJf36POk6yJV_adQssw5c", "thông tin kỹ thuật nội bộ")]
    [InlineData("Thời điểm hết hạn: 2026-12-03T09:30:00Z", "thông tin kỹ thuật nội bộ")]
    [InlineData("Thời điểm hết hạn: 2026-12-03T09:30:00+07:00", "thông tin kỹ thuật nội bộ")]
    [InlineData("expiresAtUtc đang được trả về trong payload", "thông tin kỹ thuật nội bộ")]
    [InlineData("Cấu hình GEMINI_API_KEY chưa được nạp", "thông tin kỹ thuật nội bộ")]
    [InlineData("AgentService.Api.Services.AgentChatLoopException: failed", "thông tin kỹ thuật nội bộ")]
    [InlineData("Stack trace: at Microsoft.Extensions.AI.Client.Run()", "thông tin kỹ thuật nội bộ")]
    [InlineData("LLM gọi check_my_leave_window để kiểm tra", "Mình có thể hỗ trợ")]
    [InlineData("Đơn nghỉ phép đã được tạo thành công. Mã đơn là 123456.", "Tin nhắn này chưa tạo đơn")]
    public async Task RunAsync_ProtectsInternalDisclosurePatterns(string modelReply, string expectedMarker)
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(ChatRole.Assistant, modelReply)));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Kiểm tra thông tin đơn nghỉ")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains(expectedMarker, result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("leaveTypeId", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("af9d5aeb", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("GEMINI_API_KEY", result.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Số dư phép năm 2026 của bạn còn 12 ngày.")]
    [InlineData("Ngày 03/12/2026 là ngày làm việc theo lịch HR.")]
    [InlineData("Đề xuất nghỉ phép đã được chuẩn bị. Vui lòng kiểm tra thẻ và xác nhận nếu thông tin chính xác.")]
    [InlineData("Mã đơn là gì? Tôi có thể tìm thông tin này ở trang đơn nghỉ.")]
    [InlineData("Đơn nghỉ đang chờ duyệt chưa đồng nghĩa với việc đã được chấp thuận.")]
    [InlineData("Bạn đã chọn [2, 3] ngày nghỉ phép cho hai khoảng thời gian.")]
    [InlineData("Tài liệu AUTCON về lịch nghỉ phép vẫn còn hiệu lực.")]
    [InlineData("Kết quả hợp lệ (valid) cho yêu cầu nghỉ phép.")]
    [InlineData("Phiên bản tài liệu annual-policy.version-history.rev-0002 vẫn đang được áp dụng.")]
    public async Task RunAsync_PreservesNormalBusinessResponses(string modelReply)
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(ChatRole.Assistant, modelReply)));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Hỗ trợ tôi về nghỉ phép")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal(modelReply, result.Text);
    }

    [Fact]
    public async Task RunAsync_StopsAtConfiguredIterationLimit()
    {
        var detailTool = AIFunctionFactory.Create(
            () => """{"status":"ok","date":"2026-12-02","weekday":"Thứ tư"}""",
            "get_leave_request_details");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "leave-type-call",
            "get_leave_request_details",
            new Dictionary<string, object?>())));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(detailTool),
            new AgentHostOptions { MaxIterations = 1 });

        var exception = await Assert.ThrowsAsync<AgentChatLoopException>(() =>
            loop.RunAsync(
                new AgentChatRequest([new AgentChatMessage("user", "Tìm thông tin loại nghỉ phù hợp")]),
                "Bearer agent-token",
                CancellationToken.None));

        Assert.Equal("iteration_limit", exception.Code);
        Assert.Single(
            chatClient.Invocations,
            item => item.Method.Name == nameof(IChatClient.GetResponseAsync));
    }

    [Fact]
    public async Task RunAsync_RetriesModelAfterRateLimitAndReturnsSuccessfulResponse()
    {
        var attempts = 0;
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((_, _, _) =>
            {
                attempts++;
                return attempts == 1
                    ? Task.FromException<ChatResponse>(new Google.GenAI.ClientError(
                        "rate limit",
                        (int)HttpStatusCode.TooManyRequests,
                        "RESOURCE_EXHAUSTED"))
                    : Task.FromResult(new ChatResponse(
                        new ChatMessage(ChatRole.Assistant, "Chào bạn.")));
            });
        var loop = CreateLoop(chatClient.Object, new FakeMcpSessionFactory(), new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "hello")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal("Chào bạn.", result.Text);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task RunAsync_RejectsIncompleteGeminiContinuationResponse()
    {
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, "Phản hồi chưa hoàn tất"))
        {
            RawRepresentation = new GenerateContentResponse
            {
                Candidates = [new Candidate { FinishReason = FinishReason.Continuation }]
            }
        };
        var chatClient = CreateChatClient(response);
        var loop = CreateLoop(chatClient.Object, new FakeMcpSessionFactory(), new AgentHostOptions());

        var exception = await Assert.ThrowsAsync<AgentChatLoopException>(() =>
            loop.RunAsync(
                new AgentChatRequest([new AgentChatMessage("user", "hello")]),
                "Bearer agent-token",
                CancellationToken.None));

        Assert.Equal("response_too_long", exception.Code);
        Assert.Single(chatClient.Invocations);
    }

    [Fact]
    public async Task RunAsync_StopsAfterTwoRetriesAndMapsPersistentRateLimit()
    {
        var attempts = 0;
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((_, _, _) =>
            {
                attempts++;
                return Task.FromException<ChatResponse>(new Google.GenAI.ClientError("rate limit", (int)HttpStatusCode.TooManyRequests, "RESOURCE_EXHAUSTED"));
            });
        var loop = CreateLoop(chatClient.Object, new FakeMcpSessionFactory(), new AgentHostOptions());

        var exception = await Assert.ThrowsAsync<AgentChatLoopException>(() =>
            loop.RunAsync(
                new AgentChatRequest([new AgentChatMessage("user", "hello")]),
                "Bearer agent-token",
                CancellationToken.None));

        Assert.Equal(3, attempts);
        Assert.Equal("rate_limited", exception.Code);
        Assert.Equal((int)HttpStatusCode.TooManyRequests, exception.StatusCode);
        Assert.Contains("thử lại sau", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(exception.ReferenceId);
        Assert.Equal(12, exception.ReferenceId!.Length);
    }

    [Fact]
    public async Task RunAsync_MapsPersistentServerErrorToUpstreamErrorAfterTwoRetries()
    {
        var attempts = 0;
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((_, _, _) =>
            {
                attempts++;
                return Task.FromException<ChatResponse>(new Google.GenAI.ServerError("upstream failure", (int)HttpStatusCode.ServiceUnavailable, "UNAVAILABLE"));
            });
        var loop = CreateLoop(chatClient.Object, new FakeMcpSessionFactory(), new AgentHostOptions());

        var exception = await Assert.ThrowsAsync<AgentChatLoopException>(() =>
            loop.RunAsync(
                new AgentChatRequest([new AgentChatMessage("user", "hello")]),
                "Bearer agent-token",
                CancellationToken.None));

        Assert.Equal(3, attempts);
        Assert.Equal("upstream_error", exception.Code);
        Assert.Equal((int)HttpStatusCode.BadGateway, exception.StatusCode);
        Assert.NotNull(exception.ReferenceId);
    }

    [Fact]
    public async Task RunAsync_MapsPersistentTimeoutAfterTwoRetries()
    {
        var attempts = 0;
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((_, _, _) =>
            {
                attempts++;
                return Task.FromException<ChatResponse>(new TaskCanceledException("provider timeout"));
            });
        var loop = CreateLoop(chatClient.Object, new FakeMcpSessionFactory(), new AgentHostOptions());

        var exception = await Assert.ThrowsAsync<AgentChatLoopException>(() =>
            loop.RunAsync(
                new AgentChatRequest([new AgentChatMessage("user", "hello")]),
                "Bearer agent-token",
                CancellationToken.None));

        Assert.Equal(3, attempts);
        Assert.Equal("timeout", exception.Code);
        Assert.Equal((int)HttpStatusCode.GatewayTimeout, exception.StatusCode);
    }

    [Fact]
    public async Task RunAsync_MapsUnexpectedProviderFailureToInternalErrorWithReference()
    {
        var attempts = 0;
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((_, _, _) =>
            {
                attempts++;
                return Task.FromException<ChatResponse>(new InvalidOperationException("sensitive provider detail"));
            });
        var loop = CreateLoop(chatClient.Object, new FakeMcpSessionFactory(), new AgentHostOptions());

        var exception = await Assert.ThrowsAsync<AgentChatLoopException>(() =>
            loop.RunAsync(
                new AgentChatRequest([new AgentChatMessage("user", "hello")]),
                "Bearer agent-token",
                CancellationToken.None));

        Assert.Equal(1, attempts);
        Assert.Equal("internal_error", exception.Code);
        Assert.Equal((int)HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.NotNull(exception.ReferenceId);
        Assert.Contains(exception.ReferenceId!, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sensitive provider detail", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_RetriesTransientFailureForReadOnlyTool()
    {
        var toolInvocations = 0;
        var detailTool = AIFunctionFactory.Create(
            () =>
            {
                toolInvocations++;
                if (toolInvocations <= 2)
                {
                    var errorPayload = JsonSerializer.Serialize(new
                    {
                        status = "error",
                        code = "downstream_upstream_error",
                        message = "Dịch vụ cần thiết hiện không khả dụng."
                    });
                    using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
                    {
                        isError = false,
                        content = new[] { new { type = "text", text = errorPayload } }
                    }));
                    return (object)document.RootElement.Clone();
                }

                return (object)"""{"status":"ok","date":"2026-12-03","weekday":"Thứ năm"}""";
            },
            "get_leave_request_details");

        var modelCalls = 0;
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((_, _, _) =>
            {
                modelCalls++;
                return Task.FromResult(modelCalls == 1
                    ? new ChatResponse(CreateToolCall(
                        "detail-call",
                        "get_leave_request_details",
                        new Dictionary<string, object?>()))
                    : new ChatResponse(new ChatMessage(ChatRole.Assistant, "Hôm nay là thứ năm.")));
            });
        var loop = CreateLoop(chatClient.Object, new FakeMcpSessionFactory(detailTool), new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Hôm nay là ngày nào?")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal("Hôm nay là thứ năm.", result.Text);
        Assert.Equal(3, toolInvocations);
        Assert.Equal(2, modelCalls);
    }

    [Fact]
    public async Task RunAsync_DoesNotRetryBusinessRuleErrorFromReadOnlyTool()
    {
        var toolInvocations = 0;
        var balanceTool = AIFunctionFactory.Create(
            () =>
            {
                toolInvocations++;
                const string errorPayload = """{"status":"error","code":"business_rule","message":"Không thể xác minh số dư theo yêu cầu."}""";
                using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
                {
                    isError = false,
                    content = new[] { new { type = "text", text = errorPayload } }
                }));
                return (object)document.RootElement.Clone();
            },
            "get_my_balances");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "balance-call",
            "get_my_balances",
            new Dictionary<string, object?>())));
        var loop = CreateLoop(chatClient.Object, new FakeMcpSessionFactory(balanceTool), new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Kiểm tra số dư phép")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal(1, toolInvocations);
        Assert.Equal("Số ngày bạn xin vượt số dư còn lại.", result.Text);
    }

    [Fact]
    public async Task RunAsync_DoesNotRetryProposalToolAfterTransientFailure()
    {
        var proposalInvocations = 0;
        Func<string, string, string, string, string> proposalHandler =
            (leaveTypeCode, startDate, endDate, reason) =>
            {
                proposalInvocations++;
                throw new HttpRequestException(
                    "temporary downstream failure",
                    null,
                    HttpStatusCode.ServiceUnavailable);
            };
        var proposalTool = AIFunctionFactory.Create(
            proposalHandler,
            "propose_create_leave_request");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "proposal-call",
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "ANNUAL",
                ["startDate"] = "2026-12-10",
                ["endDate"] = "2026-12-11",
                ["reason"] = "Việc gia đình"
            })));
        var loop = CreateLoop(chatClient.Object, new FakeMcpSessionFactory(proposalTool), new AgentHostOptions());

        var exception = await Assert.ThrowsAsync<AgentChatLoopException>(() =>
            loop.RunAsync(
                new AgentChatRequest([new AgentChatMessage("user", "Tạo đề xuất nghỉ phép")]),
                "Bearer agent-token",
                CancellationToken.None));

        Assert.Equal(1, proposalInvocations);
        Assert.Equal("upstream_error", exception.Code);
        Assert.NotNull(exception.ReferenceId);
    }

    [Fact]
    public async Task RunAsync_DoesNotRetryNonTransientClientError()
    {
        var attempts = 0;
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((_, _, _) =>
            {
                attempts++;
                return Task.FromException<ChatResponse>(new HttpRequestException(
                    "invalid request",
                    null,
                    HttpStatusCode.BadRequest));
            });
        var loop = CreateLoop(chatClient.Object, new FakeMcpSessionFactory(), new AgentHostOptions());

        var exception = await Assert.ThrowsAsync<AgentChatLoopException>(() =>
            loop.RunAsync(
                new AgentChatRequest([new AgentChatMessage("user", "hello")]),
                "Bearer agent-token",
                CancellationToken.None));

        Assert.Equal(1, attempts);
        Assert.Equal("internal_error", exception.Code);
        Assert.Equal((int)HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.NotNull(exception.ReferenceId);
    }

    [Fact]
    public async Task RunAsync_PassesConfiguredTemperatureToEveryModelIteration()
    {
        var responseCount = 0;
        var detailTool = AIFunctionFactory.Create(
            () => """{"status":"ok","date":"2026-12-03","weekday":"Thứ năm"}""",
            "get_leave_request_details");
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((_, options, _) =>
            {
                Assert.Equal(0.35f, options.Temperature);
                var rawConfig = Assert.IsType<GenerateContentConfig>(
                    options.RawRepresentationFactory?.Invoke(chatClient.Object));
                Assert.False(rawConfig.AutomaticContinuation);
                responseCount++;
                return Task.FromResult(responseCount == 1
                    ? new ChatResponse(CreateToolCall(
                        "detail-call",
                        "get_leave_request_details",
                        new Dictionary<string, object?>()))
                    : new ChatResponse(new ChatMessage(ChatRole.Assistant, "Hôm nay là thứ năm.")));
            });
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(detailTool),
            new AgentHostOptions { Temperature = 0.35f });

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "xin chào")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal("Hôm nay là thứ năm.", result.Text);
        Assert.Equal(2, responseCount);
    }

    private static async Task<AgentChatResponse> RunMessageThroughModelWithoutToolsAsync(
        string userMessage,
        string modelReply,
        float temperature = 0f,
        IReadOnlyList<AgentChatMessage>? previousMessages = null)
    {
        var toolInvocationCount = 0;
        var tool = AIFunctionFactory.Create(
            () =>
            {
                toolInvocationCount++;
                return "unexpected tool invocation";
            },
            "get_leave_request_details");
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(ChatRole.Assistant, modelReply)));
        var sessionFactory = new FakeMcpSessionFactory(tool);
        var loop = CreateLoop(
            chatClient.Object,
            sessionFactory,
            new AgentHostOptions { Temperature = temperature });
        var messages = previousMessages?.ToList() ?? [];
        messages.Add(new AgentChatMessage("user", userMessage));

        var result = await loop.RunAsync(
            new AgentChatRequest(messages),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Single(chatClient.Invocations);
        Assert.Equal(0, toolInvocationCount);
        Assert.Equal("Bearer agent-token", sessionFactory.Authorization);

        var invocation = Assert.Single(chatClient.Invocations);
        var options = Assert.IsType<ChatOptions>(invocation.Arguments[1]);
        Assert.Equal(temperature, options.Temperature);
        var sentMessages = Assert.IsAssignableFrom<IEnumerable<ChatMessage>>(invocation.Arguments[0]);
        var systemPrompt = Assert.Single(sentMessages, message => message.Role == ChatRole.System).Text;
        Assert.Contains("Mọi tin nhắn hợp lệ đều phải đi qua LLM", systemPrompt);
        Assert.Contains("từ chối tự nhiên và không gọi bất kỳ tool nào", systemPrompt);
        Assert.Contains("leaveTypeCode", systemPrompt);
        Assert.Contains("không truyền tên tiếng Việt, lý do hoặc cách diễn đạt tự nhiên", systemPrompt);
        return result;
    }

    private static AgentChatLoop CreateLoop(
        IChatClient chatClient,
        IAgentMcpSessionFactory sessionFactory,
        AgentHostOptions options,
        TimeProvider? timeProvider = null) =>
        new(
            chatClient,
            sessionFactory,
            options,
            new AgentPromptBuilder(timeProvider ?? TimeProvider.System),
            NullLogger<AgentChatLoop>.Instance);

    private static Mock<IChatClient> CreateChatClient(ChatResponse response)
    {
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        return chatClient;
    }

    private static ChatMessage CreateToolCall(
        string callId,
        string name,
        IDictionary<string, object?> arguments) =>
        new(
            ChatRole.Assistant,
            [new FunctionCallContent(callId, name, arguments)]);

    private sealed class FakeMcpSessionFactory(params AIFunction[] tools) : IAgentMcpSessionFactory
    {
        public string? Authorization { get; private set; }

        public Task<IAgentMcpSession> CreateAsync(
            string authorization,
            CancellationToken cancellationToken)
        {
            Authorization = authorization;
            return Task.FromResult<IAgentMcpSession>(new FakeMcpSession(tools));
        }
    }

    private sealed class FakeMcpSession(IReadOnlyList<AIFunction> tools) : IAgentMcpSession
    {
        public IReadOnlyList<AIFunction> Tools { get; } = tools;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }


    [Fact]
    public async Task RunAsync_PreservesExplicitCalendarDateRangeInsteadOfModelWorkingDayGuess()
    {
        string? capturedStartDate = null;
        string? capturedEndDate = null;
        int? capturedWorkingDays = 2;
        var proposal = AIFunctionFactory.Create(
            (string leaveTypeCode, string startDate, string reason, int? workingDays, string? endDate) =>
            {
                Assert.Equal("ANNUAL", leaveTypeCode);
                Assert.Equal("Việc gia đình", reason);
                capturedStartDate = startDate;
                capturedEndDate = endDate;
                capturedWorkingDays = workingDays;
                return """
                    {"status":"awaiting_confirmation","id":"674faee8-c0c8-41d6-bc75-f427458c983d","summary":"Nghỉ phép năm từ 2027-01-02 đến 2027-01-03 (0 ngày làm việc).","expiresAtUtc":"2026-12-08T02:00:00Z","actionStatus":"Pending"}
                    """;
            },
            "propose_create_leave_request");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "proposal-call",
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "ANNUAL",
                ["startDate"] = "2027-01-02",
                ["reason"] = "Việc gia đình",
                ["workingDays"] = 2,
                ["endDate"] = null
            })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(proposal),
            new AgentHostOptions(),
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero)));

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage("user", "Năm 2027 tôi có bao nhiêu số dư phép?"),
                new AgentChatMessage("assistant", "Bạn có thể yêu cầu nghỉ phép năm 2027."),
                new AgentChatMessage("user", "Tôi muốn nghỉ từ ngày 2/1 đến ngày 3 tháng 1."),
                new AgentChatMessage("assistant", "Bạn vui lòng cho biết lý do."),
                new AgentChatMessage("user", "Vì việc gia đình.")
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("awaiting_confirmation", result.Status);
        Assert.Equal("2027-01-02", capturedStartDate);
        Assert.Equal("2027-01-03", capturedEndDate);
        Assert.Null(capturedWorkingDays);
    }

    [Fact]
    public async Task RunAsync_AllowsUserProvidedPersonalReasonProposal()
    {
        var proposalInvocations = 0;
        var proposal = AIFunctionFactory.Create(
            (string leaveTypeCode, string startDate, string reason, int? workingDays, string? endDate) =>
            {
                proposalInvocations++;
                return $$"""{"status":"awaiting_confirmation","actionType":"LEAVE_CREATE","id":"a1e1a4b2-d319-4adf-8abc-bd61d196fddb","summary":"{{reason}}","expiresAtUtc":"2027-01-02T02:00:00Z","actionStatus":"Pending"}""";
            },
            "propose_create_leave_request");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "proposal-call",
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "ANNUAL",
                ["startDate"] = "2027-01-02",
                ["reason"] = "Lý do việc cá nhân",
                ["workingDays"] = 2,
                ["endDate"] = null
            })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(proposal),
            new AgentHostOptions(),
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero)));

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage("user", "Tôi muốn nghỉ từ ngày 2/1 đến ngày 3 tháng 1 năm 2027."),
                new AgentChatMessage("assistant", "Bạn vui lòng cho biết lý do."),
                new AgentChatMessage("user", "lý do")
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("awaiting_confirmation", result.Status);
        Assert.Equal(1, proposalInvocations);
        Assert.Single(chatClient.Invocations);
    }


    [Fact]
    public async Task RunAsync_FormatsLeaveWindowFromAuthoritativeCalendarPayload()
    {
        var window = AIFunctionFactory.Create(
            (string startDate, int? workingDays, string? endDate) =>
            {
                Assert.Equal("2026-12-02", startDate);
                Assert.Null(workingDays);
                Assert.Equal("2026-12-04", endDate);
                return """
                    {"status":"ok","startDate":"2026-12-02","endDate":"2026-12-04","workingDays":2,"workingDaysByYear":{"2026":2},"returnDate":"2026-12-07","nonWorkingDays":[{"date":"2026-12-03","reason":"HRHoliday"}],"overlapping":[]}
                    """;
            },
            "check_my_leave_window");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "window-call",
            "check_my_leave_window",
            new Dictionary<string, object?>
            {
                ["startDate"] = "2026-12-02",
                ["workingDays"] = 2,
                ["endDate"] = null
            })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(window),
            new AgentHostOptions(),
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero)));

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage("user", "Kiểm tra khoảng nghỉ từ ngày 02/12/2026 đến ngày 04/12/2026.")
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("có 2 ngày làm việc", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ngày làm việc quay lại dự kiến: 07/12/2026", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ngày nghỉ lễ theo lịch HR", result.Text, StringComparison.OrdinalIgnoreCase);
    }


    [Fact]
    public async Task RunAsync_FormatsLeaveSummaryWithSeparateReadAndDecisionScopes()
    {
        var summary = AIFunctionFactory.Create(
            () => """{"status":"ok","readScope":"All","decisionScope":"Team","total":15,"pending":2,"approved":4}""",
            "get_leave_request_summary");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "summary-call",
            "get_leave_request_summary",
            new Dictionary<string, object?>())));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(summary),
            new AgentHostOptions(),
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero)));

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage("user", "Thống kê số đơn nghỉ trong phạm vi tôi được phép xem.")
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("Tổng số đơn: 15 (toàn hệ thống)", result.Text);
        Assert.Contains("Đơn đang chờ duyệt: 2 (trong phạm vi duyệt được cấp)", result.Text);
        Assert.Contains("Đơn đã duyệt: 4 (toàn hệ thống)", result.Text);
        Assert.DoesNotContain("Thống kê đơn nghỉ toàn hệ thống", result.Text);
    }


    [Fact]
    public async Task RunAsync_ExecutesIndependentToolsInOneTurnBeforeSummarizing()
    {
        var summaryCalls = 0;
        var balanceCalls = 0;
        var summary = AIFunctionFactory.Create(
            () =>
            {
                summaryCalls++;
                return """{"status":"ok","readScope":"All","decisionScope":"Team","total":15,"pending":2,"approved":4}""";
            },
            "get_leave_request_summary");
        var balances = AIFunctionFactory.Create(
            (int? year) =>
            {
                balanceCalls++;
                Assert.Equal(2027, year);
                return "Năm 2027 chưa có dữ liệu số dư phép của bạn.";
            },
            "get_my_balances");

        var inferenceCount = 0;
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((messages, options, _) =>
            {
                inferenceCount++;
                if (inferenceCount == 1)
                {
                    Assert.Contains(options.Tools!.OfType<AIFunction>(), tool => tool.Name == "get_leave_request_summary");
                    Assert.Contains(options.Tools!.OfType<AIFunction>(), tool => tool.Name == "get_my_balances");
                    return Task.FromResult(new ChatResponse(new ChatMessage(
                        ChatRole.Assistant,
                        [
                            new FunctionCallContent(
                                "summary-call",
                                "get_leave_request_summary",
                                new Dictionary<string, object?>()),
                            new FunctionCallContent(
                                "balances-call",
                                "get_my_balances",
                                new Dictionary<string, object?> { ["year"] = 2027 })
                        ])));
                }

                var toolResults = messages
                    .SelectMany(message => message.Contents)
                    .OfType<FunctionResultContent>()
                    .ToArray();
                Assert.Equal(2, toolResults.Length);
                Assert.Contains(toolResults, result => result.CallId == "summary-call");
                Assert.Contains(toolResults, result => result.CallId == "balances-call");

                return Task.FromResult(new ChatResponse(
                    new ChatMessage(ChatRole.Assistant, "Hệ thống có 15 đơn nghỉ; năm 2027 chưa có dữ liệu số dư phép.")));
            });

        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(summary, balances),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage("user", "Thống kê số đơn nghỉ và kiểm tra số dư phép năm 2027.")
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("15 đơn nghỉ", result.Text);
        Assert.Contains("chưa có dữ liệu", result.Text);
        Assert.Equal(1, summaryCalls);
        Assert.Equal(1, balanceCalls);
        Assert.Equal(2, inferenceCount);
    }

    [Fact]
    public async Task RunAsync_UsesFirstToolResultToInvokeAnotherToolOnNextIteration()
    {
        var requestCalls = 0;
        var detailCalls = 0;
        var requests = AIFunctionFactory.Create(
            (string? status, int limit) =>
            {
                requestCalls++;
                Assert.Equal("Pending", status);
                Assert.Equal(1, limit);
                return """{"status":"ok","count":1,"requests":[{"leaveRequestId":"request-001"}]}""";
            },
            "get_my_leave_requests");
        var details = AIFunctionFactory.Create(
            (string leaveRequestId) =>
            {
                detailCalls++;
                Assert.Equal("request-001", leaveRequestId);
                return """{"status":"ok","request":{"leaveType":"ANNUAL","status":"Pending"}}""";
            },
            "get_leave_request_details");

        var inferenceCount = 0;
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((messages, _, _) =>
            {
                inferenceCount++;
                if (inferenceCount == 1)
                {
                    return Task.FromResult(new ChatResponse(CreateToolCall(
                        "requests-call",
                        "get_my_leave_requests",
                        new Dictionary<string, object?> { ["status"] = "Pending", ["limit"] = 1 })));
                }

                if (inferenceCount == 2)
                {
                    var priorToolResults = messages
                        .SelectMany(message => message.Contents)
                        .OfType<FunctionResultContent>()
                        .ToArray();
                    Assert.Contains(priorToolResults, result => result.CallId == "requests-call");

                    return Task.FromResult(new ChatResponse(CreateToolCall(
                        "details-call",
                        "get_leave_request_details",
                        new Dictionary<string, object?> { ["leaveRequestId"] = "request-001" })));
                }

                return Task.FromResult(new ChatResponse(
                    new ChatMessage(ChatRole.Assistant, "Đơn nghỉ phép năm đang chờ duyệt.")));
            });

        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(requests, details),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Xem chi tiết đơn nghỉ đang chờ duyệt mới nhất của tôi.")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal(1, requestCalls);
        Assert.Equal(1, detailCalls);
        Assert.Equal(3, inferenceCount);
    }

    [Fact]
    public async Task RunAsync_DoesNotInvokeSameToolTwiceWithIdenticalArguments()
    {
        var detailCalls = 0;
        var today = AIFunctionFactory.Create(
            () =>
            {
                detailCalls++;
                return """{"status":"ok","date":"2026-12-08","weekday":"Thứ ba"}""";
            },
            "get_leave_request_details");

        var inferenceCount = 0;
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((_, _, _) =>
            {
                inferenceCount++;
                return inferenceCount switch
                {
                    1 or 2 => Task.FromResult(new ChatResponse(CreateToolCall(
                        $"detail-call-{inferenceCount}",
                        "get_leave_request_details",
                        new Dictionary<string, object?>()))),
                    _ => Task.FromResult(new ChatResponse(
                        new ChatMessage(ChatRole.Assistant, "Hôm nay là ngày 08/12/2026.")))
                };
            });

        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(today),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Hôm nay là ngày nào?")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal(1, detailCalls);
        Assert.Equal(3, inferenceCount);
    }


    [Fact]
    public async Task RunAsync_FormatsFilteredEmployeeSummaryInsteadOfGlobalTotals()
    {
        var summary = AIFunctionFactory.Create(
            (string? departmentName, string? role, bool? isActive, bool groupByDepartment) =>
            {
                Assert.Equal("HR", departmentName);
                Assert.Null(role);
                Assert.Null(isActive);
                Assert.False(groupByDepartment);
                return """{"status":"ok","scope":"All","filtered":true,"count":3,"departmentName":"HR","role":null,"isActive":null}""";
            },
            "get_employee_summary");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "employee-summary-filter-call",
            "get_employee_summary",
            new Dictionary<string, object?>
            {
                ["departmentName"] = "HR",
                ["role"] = null,
                ["isActive"] = null,
                ["groupByDepartment"] = false
            })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(summary),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Phòng HR có bao nhiêu nhân viên?")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("phòng HR", result.Text);
        Assert.Contains("Số nhân viên phù hợp: 3", result.Text);
        Assert.DoesNotContain("Tổng số nhân viên", result.Text);
    }

    [Fact]
    public async Task RunAsync_FormatsDepartmentSummaryWithZeroCountDepartments()
    {
        var summary = AIFunctionFactory.Create(
            (string? departmentName, string? role, bool? isActive, bool groupByDepartment) =>
            {
                Assert.Null(departmentName);
                Assert.Null(role);
                Assert.Null(isActive);
                Assert.True(groupByDepartment);
                return """{"status":"ok","scope":"All","groupedByDepartment":true,"departments":[{"departmentName":"HR","count":3},{"departmentName":"IT","count":0}]}""";
            },
            "get_employee_summary");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "employee-departments-call",
            "get_employee_summary",
            new Dictionary<string, object?>
            {
                ["departmentName"] = null,
                ["role"] = null,
                ["isActive"] = null,
                ["groupByDepartment"] = true
            })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(summary),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage(
                "user",
                "Liệt kê các phòng ban và số lượng nhân viên từng phòng.")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("HR: 3 nhân viên", result.Text);
        Assert.Contains("IT: 0 nhân viên", result.Text);
    }

    [Fact]
    public async Task RunAsync_FormatsLeaveSummaryForRequestedDateRange()
    {
        var summary = AIFunctionFactory.Create(
            (string? fromDate, string? toDate, string? status) =>
            {
                Assert.Equal("2026-12-09", fromDate);
                Assert.Equal("2026-12-20", toDate);
                Assert.Null(status);
                return """{"status":"ok","readScope":"All","decisionScope":"All","fromDate":"2026-12-09","toDate":"2026-12-20","dateBasis":"leave_period_overlap","total":6,"pending":2,"approved":4}""";
            },
            "get_leave_request_summary");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "leave-summary-date-call",
            "get_leave_request_summary",
            new Dictionary<string, object?>
            {
                ["fromDate"] = "2026-12-09",
                ["toDate"] = "2026-12-20",
                ["status"] = null
            })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(summary),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage(
                "user",
                "Có bao nhiêu đơn nghỉ từ ngày 09/12 đến 20/12/2026?")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("từ 09/12/2026 đến 20/12/2026", result.Text);
        Assert.Contains("Tổng số đơn: 6", result.Text);
        Assert.DoesNotContain("Thống kê đơn nghỉ toàn hệ thống", result.Text);
    }

    [Theory]
    [InlineData("Approved", "Đơn đã duyệt", 2, "Có bao nhiêu đơn nghỉ đã duyệt từ ngày 09/12 đến 10/12/2026?")]
    [InlineData("Cancelled", "Đơn đã hủy", 3, "Có bao nhiêu đơn nghỉ đã hủy từ ngày 09/12 đến 20/12/2026?")]
    public async Task RunAsync_FormatsLeaveSummaryForRequestedStatus(
        string requestedStatus,
        string expectedMetric,
        int expectedCount,
        string userMessage)
    {
        var summary = AIFunctionFactory.Create(
            (string? fromDate, string? toDate, string? status) =>
            {
                Assert.Equal(requestedStatus, status);
                return JsonSerializer.Serialize(new
                {
                    status = "ok",
                    readScope = "All",
                    decisionScope = "All",
                    fromDate,
                    toDate,
                    statusFilter = status,
                    total = expectedCount,
                    pending = 0,
                    approved = requestedStatus == "Approved" ? expectedCount : 0,
                    rejected = requestedStatus == "Rejected" ? expectedCount : 0,
                    cancelled = requestedStatus == "Cancelled" ? expectedCount : 0
                });
            },
            "get_leave_request_summary");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "leave-summary-status-call",
            "get_leave_request_summary",
            new Dictionary<string, object?>
            {
                ["fromDate"] = "2026-12-09",
                ["toDate"] = requestedStatus == "Approved" ? "2026-12-10" : "2026-12-20",
                ["status"] = requestedStatus
            })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(summary),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", userMessage)]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains($"{expectedMetric}: {expectedCount}", result.Text);
        Assert.DoesNotContain("Tổng số đơn:", result.Text);
        Assert.DoesNotContain("Đơn đang chờ duyệt:", result.Text);
    }


}
