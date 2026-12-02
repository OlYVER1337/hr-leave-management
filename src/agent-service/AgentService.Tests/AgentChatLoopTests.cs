using System.Collections.Generic;
using System.Text.Json;
using AgentService.Api.Services;
using AgentService.Application;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace AgentService.Tests;

public sealed class AgentChatLoopTests
{
    [Fact]
    public async Task RunAsync_ExposesProposalToolToLanguageModel()
    {
        var proposal = AIFunctionFactory.Create(
            (string leaveTypeName, string startDate, string endDate, string reason) =>
                """{"status":"awaiting_confirmation"}""",
            "propose_create_leave_request");
        var balance = AIFunctionFactory.Create(
            (int? year) => """{"status":"no_data","year":2026}""",
            "get_my_balances");
        var today = AIFunctionFactory.Create(
            () => """{"status":"ok","date":"2026-12-02","weekday":"Thứ tư"}""",
            "get_today");
        var calendar = AIFunctionFactory.Create(
            (string startDate, string endDate) =>
                """{"status":"ok","workingDays":1,"overlapping":[]}""",
            "check_working_day_calendar");
        var window = AIFunctionFactory.Create(
            (string startDate, string endDate) => """{"status":"ok","workingDays":1,"returnDate":"2026-12-03","overlapping":[]}""",
            "check_my_leave_window");
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((_, options, _) =>
            {
                var tools = options.Tools!.OfType<AIFunction>().ToArray();
                Assert.Contains(tools, tool => tool.Name == "propose_create_leave_request");
                Assert.Contains(tools, tool => tool.Name == "get_my_balances");
                Assert.Contains(tools, tool => tool.Name == "get_today");
                Assert.Contains(tools, tool => tool.Name == "check_working_day_calendar");
                Assert.Contains(tools, tool => tool.Name == "check_my_leave_window");
                Assert.DoesNotContain(tools, tool => tool.Name == "find_leave_type");
                Assert.DoesNotContain(tools, tool => tool.Name == "calculate_numbers");
                return Task.FromResult(new ChatResponse(
                    new ChatMessage(ChatRole.Assistant, "Xin chào.")));
            });
        var factory = new FakeMcpSessionFactory(proposal, balance, today, calendar, window);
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
    public async Task RunAsync_RespondsToHelloWithoutCallingModelOrMcp()
    {
        var chatClient = new Mock<IChatClient>();
        var sessionFactory = new FakeMcpSessionFactory();
        var loop = CreateLoop(
            chatClient.Object,
            sessionFactory,
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "hello")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("Chào bạn", result.Text);
        Assert.Contains("tra cứu số dư phép", result.Text);
        Assert.Empty(chatClient.Invocations);
        Assert.Null(sessionFactory.Authorization);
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
    [InlineData("có được nghỉ lễ noel không")]
    [InlineData("lịch nghỉ lễ của công ty")]
    public async Task RunAsync_DoesNotClaimCompanyHolidayScheduleWithoutCalendarData(string userMessage)
    {
        var chatClient = new Mock<IChatClient>();
        var sessionFactory = new FakeMcpSessionFactory();
        var loop = CreateLoop(
            chatClient.Object,
            sessionFactory,
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", userMessage)]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("chưa có chức năng tra cứu danh sách lịch nghỉ lễ", result.Text);
        Assert.Empty(chatClient.Invocations);
        Assert.Null(sessionFactory.Authorization);
    }

    [Theory]
    [InlineData("có bao nhiêu ngày nghỉ không lương")]
    [InlineData("có bao nhiêu ngày nghỉ hông lương")]
    [InlineData("có boa nhiêu ngày nghỉ không lương")]
    public async Task RunAsync_ExplainsUnpaidLeaveHasNoFixedAnnualQuota(string userMessage)
    {
        var chatClient = new Mock<IChatClient>();
        var sessionFactory = new FakeMcpSessionFactory();
        var loop = CreateLoop(
            chatClient.Object,
            sessionFactory,
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", userMessage)]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("không có hạn mức ngày/năm cố định", result.Text);
        Assert.Contains("được phê duyệt", result.Text);
        Assert.Empty(chatClient.Invocations);
        Assert.Null(sessionFactory.Authorization);
    }

    [Fact]
    public async Task RunAsync_DoesNotInventLatestLeaveRequestHistory()

    {
        var chatClient = new Mock<IChatClient>();
        var sessionFactory = new FakeMcpSessionFactory();
        var loop = CreateLoop(
            chatClient.Object,
            sessionFactory,
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "kiểm tra đơn nghỉ phép mới nhất")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("chưa hỗ trợ tra cứu danh sách, trạng thái hoặc đơn nghỉ mới nhất", result.Text);
        Assert.Empty(chatClient.Invocations);
        Assert.Null(sessionFactory.Authorization);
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
            new AgentChatRequest([new AgentChatMessage("user", "kiểm tra đơn nghỉ phép")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("trong khoảng thời gian nào", result.Text);
        Assert.Single(chatClient.Invocations);
        Assert.Equal("Bearer agent-token", sessionFactory.Authorization);
    }

    [Fact]
    public async Task RunAsync_DoesNotTreatLatestAsLeaveHistoryWhenAssistantAskedForRequestRange()
    {
        var chatClient = new Mock<IChatClient>();
        var sessionFactory = new FakeMcpSessionFactory();
        var loop = CreateLoop(
            chatClient.Object,
            sessionFactory,
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage("assistant", "Bạn muốn kiểm tra đơn nghỉ phép trong khoảng thời gian nào?"),
                new AgentChatMessage("user", "mới nhất")
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("chưa hỗ trợ tra cứu danh sách", result.Text);
        Assert.Empty(chatClient.Invocations);
        Assert.Null(sessionFactory.Authorization);
    }

    [Fact]
    public async Task RunAsync_DoesNotInventGeneralLeaveCalendarStatusWithoutDate()
    {
        var chatClient = new Mock<IChatClient>();
        var sessionFactory = new FakeMcpSessionFactory();
        var loop = CreateLoop(
            chatClient.Object,
            sessionFactory,
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "có lịch nghỉ chưa")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("chưa có chức năng tra cứu danh sách lịch nghỉ lễ", result.Text);
        Assert.Contains("khoảng ngày cụ thể", result.Text);
        Assert.Empty(chatClient.Invocations);
        Assert.Null(sessionFactory.Authorization);
    }

    [Fact]
    public async Task RunAsync_DoesNotGuessLeaveTypeForPersonalErrands()
    {
        var chatClient = new Mock<IChatClient>();
        var sessionFactory = new FakeMcpSessionFactory();
        var loop = CreateLoop(
            chatClient.Object,
            sessionFactory,
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "nghỉ việc cá nhân thì xếp vào loại nghỉ gì")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("chưa đủ căn cứ", result.Text);
        Assert.Contains("phụ thuộc chính sách công ty", result.Text);
        Assert.DoesNotContain("là nghỉ không lương", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(chatClient.Invocations);
        Assert.Null(sessionFactory.Authorization);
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
                return """{"status":"ok","startDate":"2026-12-25","endDate":"2026-12-25","workingDays":1,"overlapping":[]}""";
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

                Assert.Contains(
                    messages,
                    item => item.Role == ChatRole.Tool &&
                            item.Contents.OfType<FunctionResultContent>().Any());
                return Task.FromResult(new ChatResponse(
                    new ChatMessage(ChatRole.Assistant, "Ngày này là ngày làm việc theo lịch HR.")));
            });
        var sessionFactory = new FakeMcpSessionFactory(calendarTool);
        var loop = CreateLoop(chatClient.Object, sessionFactory, new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "kiểm tra ngày làm việc 25/12/2026")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal("Ngày này là ngày làm việc theo lịch HR.", result.Text);
        Assert.Equal("25/12/2026", receivedStartDate);
        Assert.Equal("25/12/2026", receivedEndDate);
        Assert.Equal(2, responseCount);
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
                return """{"status":"ok","startDate":"2026-12-24","endDate":"2026-12-24","workingDays":0,"overlapping":[{"status":"Pending"}]}""";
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

                Assert.Contains(
                    messages,
                    item => item.Role == ChatRole.Tool &&
                            item.Contents.OfType<FunctionResultContent>().Any());
                return Task.FromResult(new ChatResponse(
                    new ChatMessage(
                        ChatRole.Assistant,
                        "Theo lịch HR, ngày 24/12/2026 không phải ngày làm việc; đơn nghỉ trùng ngày vẫn đang chờ duyệt.")));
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
        Assert.Contains("không phải ngày làm việc", result.Text);
        Assert.Contains("đang chờ duyệt", result.Text);
        Assert.Equal("24/12", receivedStartDate);
        Assert.Equal("24/12", receivedEndDate);
        Assert.Equal(2, responseCount);
        Assert.Equal("Bearer agent-token", sessionFactory.Authorization);
    }

    [Theory]
    [InlineData("demo 1 web hellowword bằng php")]
    [InlineData("1+1 = ?")]
    [InlineData("Viết giúp tôi một đoạn code Python")]
    public async Task RunAsync_RejectsRequestsOutsideLeaveManagementScope(string userMessage)
    {
        var chatClient = new Mock<IChatClient>();
        var sessionFactory = new FakeMcpSessionFactory();
        var loop = CreateLoop(
            chatClient.Object,
            sessionFactory,
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", userMessage)]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("chỉ hỗ trợ nghiệp vụ nghỉ phép", result.Text);
        Assert.Empty(chatClient.Invocations);
        Assert.Null(sessionFactory.Authorization);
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
    public async Task RunAsync_AsksToClarifyVagueMonthPeriodInWorkdayContext()
    {
        var chatClient = new Mock<IChatClient>();
        var sessionFactory = new FakeMcpSessionFactory();
        var loop = CreateLoop(
            chatClient.Object,
            sessionFactory,
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage("assistant", "Bạn vui lòng cho biết ngày hoặc khoảng ngày cụ thể cần kiểm tra nhé."),
                new AgentChatMessage("user", "đầu tháng")
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("khoảng thời gian cụ thể nào", result.Text);
        Assert.Empty(chatClient.Invocations);
        Assert.Null(sessionFactory.Authorization);
    }

    [Theory]
    [InlineData("Kiểm tra số dư phép năm nay của tôi")]
    [InlineData("số dư nghri phép")]
    public async Task RunAsync_UsesBalanceToolForCurrentYearQuestionWithoutPassingYear(string userMessage)
    {
        int? requestedYear = 2027;
        const string payload =
            """{"status":"ok","year":2026,"balances":[{"leaveType":"Nghỉ phép năm","year":2026,"entitled":15,"used":2,"pending":3,"available":10}]}""";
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
    public async Task RunAsync_ReturnsModelQuestionWhenLeaveDetailsAreMissing()
    {
        var proposalCalls = 0;
        var proposal = AIFunctionFactory.Create(
            (string leaveTypeName, string startDate, string endDate, string reason) =>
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
            (string leaveTypeName, string startDate, string endDate, string reason) =>
            {
                proposalCalls++;
                Assert.Equal("Nghỉ ốm", leaveTypeName);
                Assert.Equal("ngày mai", startDate);
                Assert.Equal("ngày kia", endDate);
                Assert.Equal("bị ốm", reason);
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
                ["leaveTypeName"] = "Nghỉ ốm",
                ["startDate"] = "ngày mai",
                ["endDate"] = "ngày kia",
                ["reason"] = "bị ốm"
            })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(proposal),
            new AgentHostOptions());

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
            (string leaveTypeName, string startDate, string endDate, string reason) =>
            {
                proposalCalls++;
                Assert.Equal("Nghỉ phép năm", leaveTypeName);
                Assert.Equal("ngày mai", startDate);
                Assert.Equal("10/12", endDate);
                Assert.Equal("bị ốm", reason);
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
                ["leaveTypeName"] = "Nghỉ phép năm",
                ["startDate"] = "ngày mai",
                ["endDate"] = "10/12",
                ["reason"] = "bị ốm"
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
    public async Task RunAsync_ReturnsProposalValidationErrorToModelForNaturalResponse()
    {
        IReadOnlyList<ChatMessage>? secondTurnMessages = null;
        var proposal = AIFunctionFactory.Create(
            (string leaveTypeName, string startDate, string endDate, string reason) =>
                """{"status":"error","code":"insufficient_balance","message":"Số dư phép năm không đủ cho 7 ngày làm việc."}""",
            "propose_create_leave_request");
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
                        "proposal-call",
                        "propose_create_leave_request",
                        new Dictionary<string, object?>
                        {
                            ["leaveTypeName"] = "Nghỉ phép năm",
                            ["startDate"] = "2026-12-02",
                            ["endDate"] = "2026-12-10",
                            ["reason"] = "bị ốm"
                        })));
                }

                secondTurnMessages = messages.ToArray();
                return Task.FromResult(new ChatResponse(
                    new ChatMessage(ChatRole.Assistant, "Số dư phép năm hiện không đủ cho 7 ngày làm việc nên tôi chưa tạo đề xuất.")));
            });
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
        Assert.Contains("Số dư phép năm hiện không đủ", result.Text);
        Assert.Equal(2, responseCount);
        Assert.Contains(
            secondTurnMessages!,
            message => message.Role == ChatRole.Tool &&
                       message.Contents.OfType<FunctionResultContent>().Any());
    }

    [Fact]
    public async Task RunAsync_AddsOneToolResultForEachCallBeforeContinuing()
    {
        IReadOnlyList<ChatMessage>? secondTurnMessages = null;
        var todayTool = AIFunctionFactory.Create(
            () => """{"status":"ok","date":"2026-12-02","weekday":"Thứ tư"}""",
            "get_today");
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
                        "get_today",
                        new Dictionary<string, object?>())));
                }

                secondTurnMessages = messages.ToArray();
                return Task.FromResult(new ChatResponse(
                    new ChatMessage(ChatRole.Assistant, "Hôm nay là Thứ tư, 02/12/2026.")));
            });
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(todayTool),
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
    public async Task RunAsync_FormatsBalanceResultsWithoutAnExtraModelTurn()
    {
        var balancePayload =
            """{"status":"ok","year":2026,"balances":[{"leaveType":"Nghỉ phép năm","year":2026,"entitled":12,"used":0,"pending":0,"available":12},{"leaveType":"Nghỉ ốm","year":2026,"entitled":10,"used":0,"pending":0,"available":10}]}""";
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
        const string balancePayload =
            """{"status":"ok","year":2026,"balances":[{"leaveType":"Nghỉ phép năm","entitled":15,"used":1,"pending":2,"available":12}]}""";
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
    public async Task RunAsync_FormatsBalanceResultsFromStructuredMcpContentWithCaseInsensitiveFields()
    {
        var mcpResult = new
        {
            Content = Array.Empty<object>(),
            StructuredContent = new
            {
                Status = "ok",
                Year = "2026",
                Balances = new[]
                {
                    new
                    {
                        LeaveTypeName = "Nghỉ phép năm",
                        Entitled = "15",
                        Used = "1",
                        Pending = "2",
                        Available = "12"
                    }
                }
            },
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
        Assert.Contains("Năm 2026", result.Text);
        Assert.Contains("Nghỉ phép năm: còn 12 ngày", result.Text);
        Assert.Contains("được cấp 15", result.Text);
        Assert.Contains("đã dùng 1", result.Text);
        Assert.Contains("đang chờ 2", result.Text);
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
    public async Task RunAsync_ReturnsCalendarToolErrorsToModelForNaturalExplanation()
    {
        IReadOnlyList<ChatMessage>? secondTurnMessages = null;
        var toolErrorPayload =
            """{"status":"error","code":"invalid_date_range","message":"Khoảng nghỉ không hợp lệ."}""";
        var mcpResult = JsonSerializer.Serialize(new
        {
            content = new[] { new { type = "text", text = toolErrorPayload } },
            isError = false
        });
        var windowTool = AIFunctionFactory.Create(
            (string startDate, string endDate) =>
                JsonDocument.Parse(mcpResult).RootElement.Clone(),
            "check_my_leave_window");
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
                        "calendar-call",
                        "check_my_leave_window",
                        new Dictionary<string, object?>
                        {
                            ["startDate"] = "ngày mai",
                            ["endDate"] = "ngày kia"
                        })));
                }

                secondTurnMessages = messages.ToArray();
                return Task.FromResult(new ChatResponse(
                    new ChatMessage(ChatRole.Assistant, "Khoảng nghỉ chưa hợp lệ nên tôi chưa chuẩn bị đề xuất.")));
            });
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(windowTool),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Tôi muốn nghỉ ốm ngày mai đến ngày kia.")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("chưa hợp lệ", result.Text);
        Assert.Equal(2, responseCount);
        Assert.Contains(
            secondTurnMessages!,
            message => message.Role == ChatRole.Tool &&
                       message.Contents.OfType<FunctionResultContent>().Any());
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
                Assert.Contains("2026-12-01", systemPrompt);
                Assert.Contains("năm hiện tại là 2026", systemPrompt);
                Assert.Contains("ngày mai là 2026-12-02", systemPrompt);
                Assert.Contains("ngày mốt/ngày kia là 2026-12-03", systemPrompt);
                Assert.Contains("startDate='3/12' và endDate='10/12'", systemPrompt);
                Assert.Contains("không yêu cầu nhập lại chỉ vì thiếu năm", systemPrompt);
                Assert.Contains("thứ sáu 2026-12-04", systemPrompt);
                Assert.DoesNotContain("get_my_balances", systemPrompt, StringComparison.OrdinalIgnoreCase);
                var calendarCheckIndex = systemPrompt.IndexOf("check_my_leave_window", StringComparison.OrdinalIgnoreCase);
                var proposalIndex = systemPrompt.IndexOf("propose_create_leave_request", StringComparison.OrdinalIgnoreCase);
                Assert.True(calendarCheckIndex >= 0, "System prompt phải hướng dẫn kiểm tra lịch trước.");
                Assert.True(proposalIndex > calendarCheckIndex, "System prompt phải hướng dẫn kiểm tra lịch trước khi tạo đề xuất.");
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

    [Fact]
    public async Task RunAsync_StopsAtConfiguredIterationLimit()
    {
        var todayTool = AIFunctionFactory.Create(
            () => """{"status":"ok","date":"2026-12-02","weekday":"Thứ tư"}""",
            "get_today");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "leave-type-call",
            "get_today",
            new Dictionary<string, object?>())));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(todayTool),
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

    private static AgentChatLoop CreateLoop(
        IChatClient chatClient,
        IAgentMcpSessionFactory sessionFactory,
        AgentHostOptions options,
        TimeProvider? timeProvider = null) =>
        new(
            chatClient,
            sessionFactory,
            options,
            timeProvider ?? TimeProvider.System,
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


}
