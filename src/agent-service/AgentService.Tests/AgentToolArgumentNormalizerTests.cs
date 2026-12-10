using AgentService.Api.Services;

namespace AgentService.Tests;

public sealed class AgentToolArgumentNormalizerTests
{
    [Fact]
    public void Normalize_ExplicitDateRangeOverridesModelWorkingDayGuessAndPreservesWeekend()
    {
        var conversation = new[]
        {
            ("user", "năm 2027 tôi có bao nhiêu số dư phép"),
            ("assistant", "Năm 2027, số dư ANNUAL và SICK của bạn..."),
            ("user", "tôi muốn nghỉ từ ngày 2/1 đến ngày 3 tháng 1"),
            ("assistant", "Bạn vui lòng cho biết lý do."),
            ("user", "lý do việc cá nhân")
        };
        var arguments = new Dictionary<string, object?>
        {
            ["leaveTypeCode"] = "ANNUAL",
            ["startDate"] = "2026-01-02",
            ["reason"] = "việc cá nhân",
            ["workingDays"] = 2,
            ["endDate"] = null
        };

        var result = AgentToolArgumentNormalizer.Normalize(
            "propose_create_leave_request",
            arguments,
            conversation,
            new DateOnly(2026, 12, 8));

        Assert.Equal("2027-01-02", result["startDate"]);
        Assert.Equal("2027-01-03", result["endDate"]);
        Assert.Null(result["workingDays"]);
        Assert.Equal("việc cá nhân", result["reason"]);
    }

    [Fact]
    public void Normalize_ExplicitRangeAcrossYearBoundaryKeepsBothCalendarDates()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "ANNUAL",
                ["startDate"] = "2026-12-30",
                ["workingDays"] = 4,
                ["endDate"] = null,
                ["reason"] = "Nghỉ gia đình"
            },
            [("user", "Tôi muốn nghỉ từ 30/12/2026 đến 02/01/2027")],
            new DateOnly(2026, 12, 8));

        Assert.Equal("2026-12-30", result["startDate"]);
        Assert.Equal("2027-01-02", result["endDate"]);
        Assert.Null(result["workingDays"]);
    }

    [Fact]
    public void Normalize_DurationRequestKeepsWorkingDaysWhenNoExplicitEndDateExists()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "SICK",
                ["startDate"] = "2026-12-09",
                ["workingDays"] = 2,
                ["endDate"] = null,
                ["reason"] = "Bị sốt"
            },
            [("user", "Tôi xin nghỉ 2 ngày từ ngày mai vì bị sốt")],
            new DateOnly(2026, 12, 8));

        Assert.Equal("2026-12-09", result["startDate"]);
        Assert.Equal(2, result["workingDays"]);
        Assert.Null(result["endDate"]);
    }

    [Theory]
    [InlineData("2/1/2027", "2027-01-02")]
    [InlineData("02-01-2027", "2027-01-02")]
    [InlineData("2 tháng 1 năm 2027", "2027-01-02")]
    public void Normalize_ConvertsVietnameseDateFormatsToIso(
        string rawDate,
        string expected)
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "check_working_day_calendar",
            new Dictionary<string, object?>
            {
                ["startDate"] = rawDate,
                ["endDate"] = rawDate
            },
            [("user", $"Kiểm tra ngày {rawDate}")],
            new DateOnly(2026, 12, 8));

        Assert.Equal(expected, result["startDate"]);
        Assert.Equal(expected, result["endDate"]);
    }

    [Fact]
    public void Normalize_MapsEmployeeLeaveSearchDatesToFromAndToFields()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "search_employee_leave_requests",
            new Dictionary<string, object?>
            {
                ["employeeQuery"] = "Nguyễn Văn A",
                ["status"] = "Approved",
                ["fromDate"] = "01/01/2027",
                ["toDate"] = "03/01/2027",
                ["limit"] = 10
            },
            [("user", "Tìm đơn đã duyệt từ 01/01/2027 đến 03/01/2027")],
            new DateOnly(2026, 12, 8));

        Assert.Equal("2027-01-01", result["fromDate"]);
        Assert.Equal("2027-01-03", result["toDate"]);
    }

    [Fact]
    public void Normalize_UsesExplicitRequestedYearForBalanceQuery()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "get_my_balances",
            new Dictionary<string, object?> { ["year"] = 2026 },
            [("user", "Còn năm 2027 tôi có bao nhiêu số dư phép?")],
            new DateOnly(2026, 12, 8));

        Assert.Equal(2027, result["year"]);
    }

    [Fact]
    public void Normalize_DoesNotReplaceDurationWithAnOlderUnrelatedDateRange()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "ANNUAL",
                ["startDate"] = "2026-12-10",
                ["workingDays"] = 3,
                ["endDate"] = null,
                ["reason"] = "Việc gia đình"
            },
            [
                ("user", "Tôi muốn nghỉ từ 02/12/2026 đến 03/12/2026"),
                ("user", "Tôi muốn xin nghỉ 3 ngày từ 10/12/2026 vì việc gia đình")
            ],
            new DateOnly(2026, 12, 8));

        Assert.Equal("2026-12-10", result["startDate"]);
        Assert.Equal(3, result["workingDays"]);
        Assert.Null(result["endDate"]);
    }

    [Fact]
    public void HasUnsubstantiatedGenericReason_BlocksReasonInventedByModel()
    {
        var arguments = new Dictionary<string, object?>
        {
            ["reason"] = "Lý do việc cá nhân"
        };

        Assert.True(AgentToolArgumentNormalizer.HasUnsubstantiatedGenericReason(
            arguments,
            [
                ("user", "tôi muốn nghỉ từ ngày 2/1 đến ngày 3/1"),
                ("user", "lý do")
            ]));
    }

    [Fact]
    public void HasUnsubstantiatedGenericReason_AllowsReasonExplicitlyProvidedByUser()
    {
        var arguments = new Dictionary<string, object?>
        {
            ["reason"] = "Lý do việc cá nhân"
        };

        Assert.False(AgentToolArgumentNormalizer.HasUnsubstantiatedGenericReason(
            arguments,
            [
                ("user", "tôi muốn nghỉ từ ngày 2/1 đến ngày 3/1"),
                ("user", "lý do là việc cá nhân")
            ]));
    }

    [Fact]
    public void HasUnsubstantiatedGenericReason_AllowsConcreteReasonParaphrasedByModel()
    {
        var arguments = new Dictionary<string, object?>
        {
            ["reason"] = "Bị sốt"
        };

        Assert.False(AgentToolArgumentNormalizer.HasUnsubstantiatedGenericReason(
            arguments,
            [("user", "Tôi cần nghỉ vì bị sốt.")]));
    }


    [Fact]
    public void Normalize_AddsExplicitYearEvenWhenModelOmitsOptionalYearArgument()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "get_my_balances",
            new Dictionary<string, object?>(),
            [("user", "Năm 2027 tôi còn bao nhiêu ngày phép?")],
            new DateOnly(2026, 12, 8));

        Assert.Equal(2027, result["year"]);
    }


    [Fact]
    public void HasUnsubstantiatedGenericReason_BlocksMissingReason()
    {
        var arguments = new Dictionary<string, object?> { ["reason"] = " " };

        Assert.True(AgentToolArgumentNormalizer.HasUnsubstantiatedGenericReason(
            arguments,
            [("user", "Tôi muốn nghỉ ngày mai.")]));
    }


    [Theory]
    [InlineData("check_working_day_calendar", "startDate", "endDate")]
    [InlineData("check_my_leave_window", "startDate", "endDate")]
    [InlineData("get_hr_holidays", "fromDate", "toDate")]
    [InlineData("get_my_leave_calendar", "fromDate", "toDate")]
    [InlineData("get_leave_request_summary", "fromDate", "toDate")]
    public void Normalize_PreservesExplicitDateRangesAcrossCalendarAndSummaryTools(
        string toolName,
        string startField,
        string endField)
    {
        var arguments = new Dictionary<string, object?>
        {
            [startField] = "2027-01-02",
            [endField] = null
        };
        if (toolName == "check_my_leave_window")
            arguments["workingDays"] = 2;

        var result = AgentToolArgumentNormalizer.Normalize(
            toolName,
            arguments,
            [("user", "Ngày 2/1/2027 đến ngày 3/1/2027 tôi muốn kiểm tra lịch.")],
            new DateOnly(2026, 12, 8));

        Assert.Equal("2027-01-02", result[startField]);
        Assert.Equal("2027-01-03", result[endField]);
        if (toolName == "check_my_leave_window")
            Assert.Null(result["workingDays"]);
    }

    [Theory]
    [InlineData("Tôi muốn nghỉ phép: 02/01/2027 – 03/01/2027.")]
    [InlineData("Tôi muốn nghỉ phép: 02/01/2027 - 03/01/2027.")]
    public void Normalize_RecognizesDateRangeWrittenWithDashWithoutTu(string userMessage)
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "ANNUAL",
                ["startDate"] = "2027-01-02",
                ["workingDays"] = 2,
                ["endDate"] = null,
                ["reason"] = "Việc gia đình"
            },
            [("user", userMessage)],
            new DateOnly(2026, 12, 8));

        Assert.Equal("2027-01-02", result["startDate"]);
        Assert.Equal("2027-01-03", result["endDate"]);
        Assert.Null(result["workingDays"]);
    }


    [Fact]
    public void Normalize_PreservesRelativeDateRangeAsCalendarDates()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "ANNUAL",
                ["startDate"] = "2026-12-09",
                ["workingDays"] = 2,
                ["endDate"] = null,
                ["reason"] = "Việc gia đình"
            },
            [("user", "Tôi muốn nghỉ từ ngày mai đến ngày mốt.")],
            new DateOnly(2026, 12, 8));

        Assert.Equal("2026-12-09", result["startDate"]);
        Assert.Equal("2026-12-10", result["endDate"]);
        Assert.Null(result["workingDays"]);
    }


    [Fact]
    public void Normalize_DoesNotReuseDateRangeAfterSeveralUnrelatedUserTurns()
    {
        var conversation = new[]
        {
            ("user", "Tôi muốn nghỉ từ ngày 2/1 đến ngày 3/1 năm 2027."),
            ("user", "Kiểm tra số dư phép của tôi."),
            ("user", "Thống kê số đơn nghỉ trong phạm vi quyền."),
            ("user", "Ngày 1/1/2027 là ngày gì?"),
            ("user", "Tôi muốn xin nghỉ phép 3 ngày vì việc gia đình.")
        };
        var result = AgentToolArgumentNormalizer.Normalize(
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "ANNUAL",
                ["startDate"] = "2026-12-10",
                ["workingDays"] = 3,
                ["endDate"] = null,
                ["reason"] = "Việc gia đình"
            },
            conversation,
            new DateOnly(2026, 12, 8));

        Assert.Equal("2026-12-10", result["startDate"]);
        Assert.Equal(3, result["workingDays"]);
        Assert.Null(result["endDate"]);
    }


    [Fact]
    public void Normalize_DoesNotInheritAnOldYearFromAnUnrelatedRequest()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "ANNUAL",
                ["startDate"] = "2028-02-02",
                ["workingDays"] = 2,
                ["endDate"] = null,
                ["reason"] = "Việc gia đình"
            },
            [
                ("user", "Năm 2028 tôi có bao nhiêu số dư phép?"),
                ("user", "Kiểm tra số dư phép của tôi."),
                ("user", "Kiểm tra số đơn nghỉ."),
                ("user", "Ngày 1/1 là ngày gì?"),
                ("user", "Tôi muốn nghỉ từ 02/02 đến 03/02 vì việc gia đình.")
            ],
            new DateOnly(2027, 1, 1));

        Assert.Equal("2027-02-02", result["startDate"]);
        Assert.Equal("2027-02-03", result["endDate"]);
        Assert.Null(result["workingDays"]);
    }

    [Fact]
    public void Normalize_PreservesRelativeDateRangeUsingDayKia()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "ANNUAL",
                ["startDate"] = "2026-12-09",
                ["workingDays"] = 2,
                ["endDate"] = null,
                ["reason"] = "Việc gia đình"
            },
            [("user", "Tôi muốn nghỉ từ ngày mai đến ngày kia.")],
            new DateOnly(2026, 12, 8));

        Assert.Equal("2026-12-09", result["startDate"]);
        Assert.Equal("2026-12-10", result["endDate"]);
        Assert.Null(result["workingDays"]);
    }


    [Fact]
    public void Normalize_UsesNextUpcomingYearForYearlessFutureLeaveRangeAfterYearHasElapsed()
    {
        var conversation = new[]
        {
            ("user", "Năm 2027 tôi có bao nhiêu số dư phép?"),
            ("user", "Còn năm 2026?"),
            ("user", "Thống kê số đơn nghỉ trong phạm vi tôi được phép xem."),
            ("user", "Ngày 1/1 là ngày gì?"),
            ("user", "Tôi muốn nghỉ từ ngày 2/1 đến ngày 3 tháng 1."),
            ("user", "Vì việc gia đình.")
        };
        var result = AgentToolArgumentNormalizer.Normalize(
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "ANNUAL",
                ["startDate"] = "2027-01-02",
                ["workingDays"] = 2,
                ["endDate"] = null,
                ["reason"] = "Việc gia đình"
            },
            conversation,
            new DateOnly(2026, 12, 8));

        Assert.Equal("2027-01-02", result["startDate"]);
        Assert.Equal("2027-01-03", result["endDate"]);
        Assert.Null(result["workingDays"]);
    }

    [Fact]
    public void Normalize_DoesNotShiftExplicitPastYearForLeaveRange()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "propose_create_leave_request",
            new Dictionary<string, object?>
            {
                ["leaveTypeCode"] = "ANNUAL",
                ["startDate"] = "2026-01-02",
                ["workingDays"] = 2,
                ["endDate"] = null,
                ["reason"] = "Việc gia đình"
            },
            [("user", "Tôi muốn nghỉ từ ngày 2/1/2026 đến ngày 3/1/2026.")],
            new DateOnly(2026, 12, 8));

        Assert.Equal("2026-01-02", result["startDate"]);
        Assert.Equal("2026-01-03", result["endDate"]);
        Assert.Null(result["workingDays"]);
    }


    [Fact]
    public void HasUnsubstantiatedGenericReason_DoesNotReuseReasonFromOlderLeaveRequest()
    {
        var arguments = new Dictionary<string, object?>
        {
            ["reason"] = "Lý do việc cá nhân"
        };

        Assert.True(AgentToolArgumentNormalizer.HasUnsubstantiatedGenericReason(
            arguments,
            [
                ("user", "Lần trước tôi xin nghỉ vì việc cá nhân."),
                ("user", "Kiểm tra số dư phép năm nay."),
                ("user", "Ngày 1/1 là ngày gì?"),
                ("user", "Tôi muốn nghỉ từ 2/1 đến 3/1."),
                ("user", "lý do")
            ]));
    }


    [Fact]
    public void Normalize_EnablesDepartmentGroupingWhenUserRequestsEveryDepartment()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "get_employee_summary",
            new Dictionary<string, object?> { ["groupByDepartment"] = false },
            [("user", "Liệt kê các phòng ban và số lượng nhân viên từng phòng.")],
            new DateOnly(2026, 12, 8));

        Assert.True(Assert.IsType<bool>(result["groupByDepartment"]));
    }

    [Theory]
    [InlineData("Tổng hợp dữ liệu nhiều phòng ban")]
    [InlineData("Thống kê theo phòng ban")]
    [InlineData("Có bao nhiêu nhân viên từng phòng?")]
    public void Normalize_RecognizesAlternativeDepartmentGroupingPhrases(string userMessage)
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "get_employee_summary",
            new Dictionary<string, object?> { ["groupByDepartment"] = false },
            [("user", userMessage)],
            new DateOnly(2026, 12, 8));

        Assert.True(Assert.IsType<bool>(result["groupByDepartment"]));
    }

    [Fact]
    public void Normalize_DoesNotEnableDepartmentGroupingForSingleDepartmentQuery()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "get_employee_summary",
            new Dictionary<string, object?> { ["departmentName"] = "HR", ["groupByDepartment"] = false },
            [("user", "Phòng HR có bao nhiêu nhân viên?")],
            new DateOnly(2026, 12, 8));

        Assert.False(Assert.IsType<bool>(result["groupByDepartment"]));
    }

    [Theory]
    [InlineData("Có bao nhiêu đơn nghỉ đã duyệt từ ngày 09/12 đến 10/12/2026?", "Approved")]
    [InlineData("Có bao nhiêu đơn nghỉ đã hủy từ ngày 09/12 đến 20/12/2026?", "Cancelled")]
    [InlineData("Có bao nhiêu đơn nghỉ đã từ chối?", "Rejected")]
    [InlineData("Có bao nhiêu đơn nghỉ đang chờ duyệt?", "Pending")]
    public void Normalize_MapsExplicitVietnameseStatusToSummaryFilter(
        string userMessage,
        string expectedStatus)
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "get_leave_request_summary",
            new Dictionary<string, object?> { ["fromDate"] = null, ["toDate"] = null, ["status"] = null },
            [("user", userMessage)],
            new DateOnly(2026, 12, 8));

        Assert.Equal(expectedStatus, result["status"]);
    }

    [Fact]
    public void Normalize_DoesNotReuseStatusFromAnOlderSummaryRequest()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "get_leave_request_summary",
            new Dictionary<string, object?> { ["status"] = null },
            [
                ("user", "Có bao nhiêu đơn nghỉ đã hủy?"),
                ("user", "Có bao nhiêu đơn nghỉ từ ngày 09/12 đến 20/12/2026?")
            ],
            new DateOnly(2026, 12, 8));

        Assert.Null(result["status"]);
    }

    [Fact]
    public void Normalize_MapsExplicitVietnameseLeaveRangeToSummaryDateFilters()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "get_leave_request_summary",
            new Dictionary<string, object?>
            {
                ["fromDate"] = null,
                ["toDate"] = null
            },
            [("user", "Có bao nhiêu đơn nghỉ từ ngày 09/12 đến 20/12/2026?")],
            new DateOnly(2026, 12, 8));

        Assert.Equal("2026-12-09", result["fromDate"]);
        Assert.Equal("2026-12-20", result["toDate"]);
    }

    [Fact]
    public void Normalize_MapsSummaryRangeAcrossYearBoundaryWhenOnlyEndHasYear()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "get_leave_request_summary",
            new Dictionary<string, object?>
            {
                ["fromDate"] = null,
                ["toDate"] = null
            },
            [("user", "Có bao nhiêu đơn nghỉ từ ngày 29/12 đến 03/01/2027?")],
            new DateOnly(2026, 12, 8));

        Assert.Equal("2026-12-29", result["fromDate"]);
        Assert.Equal("2027-01-03", result["toDate"]);
    }


    [Fact]
    public void Normalize_EnablesRecentEmployeeLeaveSearchFromExplicitRequest()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "search_employee_leave_requests",
            new Dictionary<string, object?>
            {
                ["employeeQuery"] = "Manager001",
                ["recent"] = false,
                ["limit"] = 10
            },
            [("user", "Tìm nhân viên Manager001 và cho tôi biết thông tin cùng 10 đơn nghỉ gần đây.")],
            new DateOnly(2026, 12, 8));

        Assert.Equal(true, result["recent"]);
    }

    [Fact]
    public void Normalize_PreservesRecentIntentWhenUserSelectsEmployeeCode()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "search_employee_leave_requests",
            new Dictionary<string, object?>
            {
                ["employeeQuery"] = "Manager001",
                ["recent"] = false
            },
            [
                ("user", "Tìm nhân viên Nguyễn Văn A và cho tôi biết hồ sơ cùng 10 đơn nghỉ gần đây."),
                ("user", "Manager001")
            ],
            new DateOnly(2026, 12, 8));

        Assert.Equal(true, result["recent"]);
    }

    [Fact]
    public void Normalize_MultiStatusSummaryClearsSingleStatusFilter()
    {
        var result = AgentToolArgumentNormalizer.Normalize(
            "get_leave_request_summary",
            new Dictionary<string, object?>
            {
                ["status"] = "Approved",
                ["fromDate"] = null,
                ["toDate"] = null
            },
            [("user", "Thống kê số nhân viên theo các trạng thái đang chờ duyệt, đã duyệt, đã từ chối và đã hủy trong tháng 12/2026.")],
            new DateOnly(2026, 12, 8));

        Assert.Null(result["status"]);
    }

}
