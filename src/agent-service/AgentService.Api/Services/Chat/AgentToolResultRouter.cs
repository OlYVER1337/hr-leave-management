using System.Text.Json;
using AgentService.Application;
using Microsoft.Extensions.AI;

namespace AgentService.Api.Services;

public sealed class AgentToolResultRouter(ILogger<AgentChatLoop> logger)
{
    internal AgentChatResponse? Route(
        string toolName,
        int functionCallCount,
        string resultText)
    {
        var expectedActionType = GetPendingActionType(toolName);
        if (expectedActionType is not null &&
            AgentToolResultParser.TryReadPendingAction(resultText, expectedActionType, out var pendingAction) &&
            pendingAction is not null)
        {
            var confirmationMessage = pendingAction.ActionType switch
            {
                "LEAVE_CANCEL" => "Đề xuất hủy đơn nghỉ đã được chuẩn bị. Vui lòng kiểm tra thẻ bên dưới và xác nhận nếu thông tin chính xác.",
                "LEAVE_DECISION" when pendingAction.Decision == "approve" => "Đề xuất duyệt đơn nghỉ đã được chuẩn bị. Vui lòng kiểm tra thẻ bên dưới và xác nhận nếu thông tin chính xác.",
                "LEAVE_DECISION" when pendingAction.Decision == "reject" => "Đề xuất từ chối đơn nghỉ đã được chuẩn bị. Vui lòng kiểm tra thẻ bên dưới và xác nhận nếu thông tin chính xác.",
                _ => "Đề xuất nghỉ phép đã được chuẩn bị. Vui lòng kiểm tra thẻ bên dưới và xác nhận nếu thông tin chính xác."
            };
            return new AgentChatResponse(
                "awaiting_confirmation",
                confirmationMessage,
                pendingAction);
        }

        if (toolName == "get_employee_summary")
        {
            if (AgentToolResultParser.TryReadToolError(
                resultText, out var employeeSummaryErrorCode, out _))
            {
                logger.LogWarning(
                    "Employee summary tool returned a mapped error: errorCode={ErrorCode}.",
                    employeeSummaryErrorCode);
                if (functionCallCount == 1)
                {
                    return Completed(AgentErrorMapper.GetToolErrorMessage(employeeSummaryErrorCode));
                }
            }

            if (!AgentToolResultParser.TryFormatEmployeeSummaryResult(resultText, out var employeeSummaryMessage))
            {
                LogUnsupportedPayload("employee summary", resultText);
                throw InvalidResponse(
                    "invalid_employee_summary_response",
                    "Không thể đọc thống kê nhân sự. Vui lòng thử lại.",
                    StatusCodes.Status502BadGateway);
            }

            if (functionCallCount == 1)
                return Completed(employeeSummaryMessage);
        }

        if (toolName == "list_managed_employees" &&
            !AgentToolResultParser.TryReadToolError(resultText, out _, out _))
        {
            if (!AgentToolResultParser.TryFormatManagedEmployeesResult(resultText, out var managedEmployeesMessage))
            {
                LogUnsupportedPayload("managed employees", resultText);
                throw InvalidResponse(
                    "invalid_employee_list_response",
                    "Không thể đọc danh sách nhân viên. Vui lòng thử lại.",
                    StatusCodes.Status502BadGateway);
            }

            if (functionCallCount == 1)
                return Completed(managedEmployeesMessage);
        }

        if (functionCallCount == 1 &&
            toolName == "search_employee_information" &&
            AgentToolResultParser.TryFormatEmployeeInformationResult(resultText, out var employeeInformationMessage))
        {
            return Completed(employeeInformationMessage);
        }

        if (functionCallCount == 1 &&
            toolName == "search_employee_leave_requests" &&
            AgentToolResultParser.TryFormatAmbiguousEmployeeResult(resultText, out var employeeSelectionMessage))
        {
            return Completed(employeeSelectionMessage);
        }

        if (functionCallCount == 1 &&
            toolName == "search_employee_leave_requests" &&
            AgentToolResultParser.TryFormatEmployeeLeaveRequestsResult(resultText, out var employeeLeaveRequestsMessage))
        {
            return Completed(employeeLeaveRequestsMessage);
        }

        if (functionCallCount == 1 &&
            toolName == "get_my_leave_requests" &&
            AgentToolResultParser.TryFormatEmployeeLeaveRequestsResult(resultText, out var myLeaveRequestsMessage))
        {
            return Completed(myLeaveRequestsMessage);
        }

        if (AgentToolResultParser.TryReadToolError(resultText, out var toolErrorCode, out _))
        {
            logger.LogWarning(
                "Agent tool returned mapped error: tool={ToolName}, errorCode={ErrorCode}.",
                toolName,
                toolErrorCode);
            if (functionCallCount == 1)
                return Completed(AgentErrorMapper.GetToolErrorMessage(toolErrorCode));
        }

        if (toolName == "get_leave_request_summary")
        {
            if (!AgentToolResultParser.TryFormatLeaveRequestSummaryResult(resultText, out var leaveSummaryMessage))
            {
                LogUnsupportedPayload("leave request summary", resultText);
                throw InvalidResponse(
                    "invalid_leave_summary_response",
                    "Không thể đọc thống kê đơn nghỉ trong phạm vi quyền hiện tại. Vui lòng thử lại.",
                    StatusCodes.Status502BadGateway);
            }

            if (functionCallCount == 1)
                return Completed(leaveSummaryMessage);
        }

        if (functionCallCount == 1 &&
            toolName == "propose_create_leave_request" &&
            AgentToolResultParser.TryFormatOverlappingLeaveWindow(resultText, out var overlapMessage))
        {
            return Completed(overlapMessage);
        }

        if (toolName is "propose_create_leave_request"
            or "propose_cancel_leave_request"
            or "propose_leave_decision"
            or "propose_approve_latest_leave_request")
        {
            logger.LogError("The leave action proposal tool returned an invalid response.");
            throw InvalidResponse(
                "invalid_proposal_response",
                "Không thể xác minh kết quả chuẩn bị đơn nghỉ. Chưa tạo đơn.",
                StatusCodes.Status502BadGateway);
        }

        if (toolName == "get_my_balances")
        {
            if (!AgentToolResultParser.TryGetPlainToolText(resultText, out var balanceMessage))
            {
                LogUnsupportedPayload("balance", resultText);
                throw InvalidResponse(
                    "invalid_balance_response",
                    "Không thể đọc dữ liệu số dư phép. Vui lòng thử lại.",
                    StatusCodes.Status502BadGateway);
            }

            if (functionCallCount == 1)
                return Completed(balanceMessage);
        }

        if (toolName == "check_working_day_calendar")
        {
            if (!AgentToolResultParser.TryFormatCalendarResult(resultText, out var calendarMessage))
            {
                LogUnsupportedPayload("calendar", resultText);
                throw InvalidResponse(
                    "invalid_calendar_response",
                    "Không thể xác minh lịch làm việc cho khoảng ngày này. Vui lòng thử lại.",
                    StatusCodes.Status502BadGateway);
            }

            if (functionCallCount == 1)
                return Completed(calendarMessage);
        }

        if (toolName == "check_my_leave_window")
        {
            if (!AgentToolResultParser.TryFormatLeaveWindowResult(resultText, out var leaveWindowMessage))
            {
                LogUnsupportedPayload("leave window", resultText);
                throw InvalidResponse(
                    "invalid_leave_window_response",
                    "Không thể xác minh lịch nghỉ trong khoảng ngày này. Vui lòng thử lại.",
                    StatusCodes.Status502BadGateway);
            }

            if (functionCallCount == 1)
                return Completed(leaveWindowMessage);
        }

        return null;
    }

    private static AgentChatResponse Completed(string text) =>
        new("completed", AgentResponseProtector.Protect(text));

    private static AgentChatLoopException InvalidResponse(
        string code,
        string message,
        int statusCode) =>
        new(code, message, statusCode);

    private void LogUnsupportedPayload(string toolLabel, string resultText)
    {
        logger.LogWarning(
            "The {ToolLabel} tool returned an unsupported payload shape: {PayloadShape}.",
            toolLabel,
            AgentToolResultParser.DescribePayloadShape(resultText));
    }

    private static string? GetPendingActionType(string toolName) =>
        toolName switch
        {
            "propose_create_leave_request" => "LEAVE_CREATE",
            "propose_cancel_leave_request" => "LEAVE_CANCEL",
            "propose_leave_decision" or "propose_approve_latest_leave_request" => "LEAVE_DECISION",
            _ => null
        };
}
