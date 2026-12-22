using System.Globalization;
using System.Text.Json;
using AgentService.Application;
using Microsoft.Extensions.AI;

namespace AgentService.Api.Services;

internal static class AgentToolResultParser
{
    internal static string ToResultText(object? result) => result switch
    {
        string text => ExtractMcpToolText(text),
        TextContent textContent => ExtractMcpToolText(textContent.Text),
        IEnumerable<AIContent> contentItems => ExtractMcpToolText(
            string.Join(
                Environment.NewLine,
                contentItems.OfType<TextContent>().Select(content => content.Text))),
        JsonElement element when element.ValueKind == JsonValueKind.String =>
            ExtractMcpToolText(element.GetString() ?? string.Empty),
        JsonElement element => ExtractMcpToolText(element),
        _ => ExtractMcpToolText(JsonSerializer.Serialize(result))
    };

    internal static string ExtractMcpToolText(string result)
    {
        try
        {
            using var document = JsonDocument.Parse(result);
            return ExtractMcpToolText(document.RootElement);
        }
        catch (JsonException)
        {
            // Một số adapter trả JSON đã được encode thành chuỗi JSON.
            return result;
        }
    }

    internal static string ExtractMcpToolText(JsonElement result)
    {
        if (result.ValueKind == JsonValueKind.String)
        {
            var text = result.GetString();
            return string.IsNullOrWhiteSpace(text)
                ? result.GetRawText()
                : ExtractMcpToolText(text);
        }

        if (result.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in result.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object &&
                    TryGetPropertyIgnoreCase(item, "text", out var textBlock) &&
                    textBlock.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(textBlock.GetString()))
                {
                    return ExtractMcpToolText(textBlock.GetString()!);
                }
            }

            return result.GetRawText();
        }

        if (result.ValueKind != JsonValueKind.Object)
        {
            return result.GetRawText();
        }

        if (TryGetPropertyIgnoreCase(result, "content", out var content) &&
            content.ValueKind == JsonValueKind.Array)
        {
            var textBlocks = content.EnumerateArray()
                .Where(block =>
                    block.ValueKind == JsonValueKind.Object &&
                    TryGetPropertyIgnoreCase(block, "text", out var text) &&
                    text.ValueKind == JsonValueKind.String)
                .Select(block =>
                {
                    TryGetPropertyIgnoreCase(block, "text", out var text);
                    return text.GetString();
                })
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .ToArray();
            if (textBlocks.Length > 0)
            {
                return ExtractMcpToolText(string.Join(Environment.NewLine, textBlocks));
            }
        }

        foreach (var propertyName in new[] { "structuredContent", "result", "data", "payload", "output" })
        {
            if (TryGetPropertyIgnoreCase(result, propertyName, out var nested) &&
                nested.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                return ExtractMcpToolText(nested);
            }
        }

        return result.GetRawText();
    }

    internal static bool TryGetPropertyIgnoreCase(
        JsonElement element,
        string propertyName,
        out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    internal static bool TryReadPendingAction(
        string result,
        string expectedActionType,
        out AgentPendingActionCard? pendingAction)
    {
        pendingAction = null;
        if (expectedActionType is not ("LEAVE_CREATE" or "LEAVE_CANCEL" or "LEAVE_DECISION"))
            return false;

        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (!root.TryGetProperty("status", out var status) ||
                status.ValueKind != JsonValueKind.String ||
                status.GetString() != "awaiting_confirmation" ||
                !root.TryGetProperty("id", out var idElement) ||
                !idElement.TryGetGuid(out var id) ||
                !root.TryGetProperty("summary", out var summaryElement) ||
                summaryElement.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("expiresAtUtc", out var expiryElement) ||
                !expiryElement.TryGetDateTime(out var expiry) ||
                !root.TryGetProperty("actionStatus", out var actionStatusElement) ||
                actionStatusElement.ValueKind != JsonValueKind.String)
                return false;

            if (root.TryGetProperty("actionType", out var actionTypeElement) &&
                (actionTypeElement.ValueKind != JsonValueKind.String ||
                 !string.Equals(actionTypeElement.GetString(), expectedActionType, StringComparison.Ordinal)))
                return false;

            string? decision = null;
            if (expectedActionType == "LEAVE_DECISION")
            {
                if (!root.TryGetProperty("decision", out var decisionElement) ||
                    decisionElement.ValueKind != JsonValueKind.String)
                    return false;

                decision = decisionElement.GetString()?.Trim().ToLowerInvariant();
                if (decision is not ("approve" or "reject"))
                    return false;
            }

            pendingAction = new AgentPendingActionCard(
                id,
                summaryElement.GetString() ?? string.Empty,
                expiry,
                actionStatusElement.GetString() ?? "Pending",
                expectedActionType,
                decision);
            return !string.IsNullOrWhiteSpace(pendingAction.Summary);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static string? TryReadToolErrorMessage(string result) =>
        TryReadToolError(result, out _, out var message)
            ? message
            : null;

    internal static bool TryReadToolStatus(string result, out string status)
    {
        status = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(result);
            if (TryGetPropertyIgnoreCase(document.RootElement, "status", out var statusElement) &&
                statusElement.ValueKind == JsonValueKind.String)
            {
                status = statusElement.GetString() ?? string.Empty;
                return !string.IsNullOrWhiteSpace(status);
            }
        }
        catch (JsonException)
        {
        }

        return false;
    }

    internal static bool TryReadToolError(
        string result,
        out string code,
        out string message)
    {
        code = string.Empty;
        message = string.Empty;

        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (!TryGetPropertyIgnoreCase(root, "status", out var status) ||
                status.ValueKind != JsonValueKind.String ||
                !string.Equals(status.GetString(), "error", StringComparison.OrdinalIgnoreCase) ||
                !TryGetPropertyIgnoreCase(root, "message", out var messageElement) ||
                messageElement.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(messageElement.GetString()))
            {
                return false;
            }

            message = messageElement.GetString()!;
            if (TryGetPropertyIgnoreCase(root, "code", out var codeElement) &&
                codeElement.ValueKind == JsonValueKind.String)
            {
                code = codeElement.GetString() ?? string.Empty;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryFormatAmbiguousEmployeeResult(string result, out string responseText)
    {
        responseText = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (!TryGetPropertyIgnoreCase(root, "status", out var status) ||
                status.ValueKind != JsonValueKind.String ||
                !string.Equals(status.GetString(), "ambiguous", StringComparison.OrdinalIgnoreCase))
                return false;

            var candidates = new List<string>();
            if (TryGetPropertyIgnoreCase(root, "candidates", out var items) &&
                items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    if (!TryGetPropertyIgnoreCase(item, "fullName", out var nameElement) ||
                        nameElement.ValueKind != JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(nameElement.GetString()))
                        continue;

                    var name = nameElement.GetString()!.Trim();
                    var code = TryGetPropertyIgnoreCase(item, "code", out var codeElement) &&
                               codeElement.ValueKind == JsonValueKind.String
                        ? codeElement.GetString()?.Trim()
                        : null;
                    var label = string.IsNullOrWhiteSpace(code)
                        ? name
                        : $"{name} (Mã nhân viên: {code})";
                    if (!candidates.Contains(label, StringComparer.OrdinalIgnoreCase))
                        candidates.Add(label);
                    if (candidates.Count == 10)
                        break;
                }
            }

            responseText = candidates.Count == 0
                ? "Có nhiều nhân viên phù hợp với tên bạn cung cấp. Vui lòng cho biết mã nhân viên hoặc họ tên đầy đủ để phân biệt. Chưa thực hiện tra cứu đơn nghỉ."
                : "Có nhiều nhân viên phù hợp với tên bạn cung cấp. Bạn muốn tra cứu đơn nghỉ của ai?\n" +
                  string.Join("\n", candidates.Select((candidate, index) => $"{index + 1}. {candidate}")) +
                  "\nVui lòng chọn theo mã nhân viên. Chưa thực hiện tra cứu đơn nghỉ.";
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryFormatManagedEmployeesResult(string result, out string responseText)
    {
        responseText = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (!TryGetPropertyIgnoreCase(root, "status", out var status) ||
                status.ValueKind != JsonValueKind.String ||
                !string.Equals(status.GetString(), "ok", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!TryGetPropertyIgnoreCase(root, "employees", out var employees) ||
                employees.ValueKind != JsonValueKind.Array)
                return false;

            var lines = new List<string>();
            foreach (var employee in employees.EnumerateArray())
            {
                if (!TryGetPropertyIgnoreCase(employee, "fullName", out var name) ||
                    name.ValueKind != JsonValueKind.String)
                    continue;

                string? ReadText(string property) =>
                    TryGetPropertyIgnoreCase(employee, property, out var element) &&
                    element.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(element.GetString())
                        ? element.GetString()!.Trim()
                        : null;

                var fields = new List<string> { $"Họ tên: {name.GetString()!.Trim()}" };
                void AddField(string label, string? value)
                {
                    if (!string.IsNullOrWhiteSpace(value))
                        fields.Add($"{label}: {value}");
                }

                AddField("Mã nhân viên", ReadText("code"));
                AddField("Email", ReadText("email"));
                AddField("Vai trò", ReadText("role"));
                var hireDate = ReadText("hireDate");
                AddField(
                    "Ngày vào làm",
                    DateOnly.TryParseExact(
                        hireDate,
                        "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var parsedHireDate)
                        ? FormatCalendarDate(parsedHireDate)
                        : hireDate);
                if (TryGetPropertyIgnoreCase(employee, "isActive", out var activeElement) &&
                    activeElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    AddField("Trạng thái", activeElement.GetBoolean() ? "Đang hoạt động" : "Ngừng hoạt động");
                AddField("Phòng ban", ReadText("departmentName"));
                AddField("Quản lý trực tiếp", ReadText("managerName"));
                lines.Add($"- {string.Join(" | ", fields)}");
            }

            var scope = TryGetPropertyIgnoreCase(root, "scope", out var scopeElement) &&
                        scopeElement.ValueKind == JsonValueKind.String
                ? scopeElement.GetString()
                : null;
            var scopeLabel = string.Equals(scope, "Team", StringComparison.OrdinalIgnoreCase)
                ? "trong phạm vi quản lý"
                : string.Equals(scope, "All", StringComparison.OrdinalIgnoreCase)
                    ? "toàn hệ thống"
                    : "trong phạm vi được cấp";
            var returnedCount = TryGetPropertyIgnoreCase(root, "returnedCount", out var returnedElement) &&
                               returnedElement.ValueKind == JsonValueKind.Number &&
                               returnedElement.TryGetInt32(out var parsedReturned)
                ? parsedReturned
                : lines.Count;
            var totalCount = TryGetPropertyIgnoreCase(root, "totalCount", out var totalElement) &&
                             totalElement.ValueKind == JsonValueKind.Number &&
                             totalElement.TryGetInt32(out var parsedTotal)
                ? parsedTotal
                : returnedCount;
            var page = TryGetPropertyIgnoreCase(root, "page", out var pageElement) &&
                       pageElement.ValueKind == JsonValueKind.Number &&
                       pageElement.TryGetInt32(out var parsedPage) &&
                       parsedPage >= 1
                ? parsedPage
                : 1;
            var mayHaveMore = TryGetPropertyIgnoreCase(root, "mayHaveMore", out var moreElement) &&
                              moreElement.ValueKind == JsonValueKind.True;

            responseText = lines.Count == 0
                ? $"**Danh sách nhân viên {scopeLabel}**\nKhông có nhân viên phù hợp."
                : $"**Danh sách nhân viên {scopeLabel}**\n" +
                  $"**Số nhân viên trả về: {returnedCount}/{totalCount}**\n" +
                  $"{string.Join("\n", lines)}" +
                  (mayHaveMore
                      ? $"\nCòn nhân viên khác (đang hiển thị trang {page}). Hãy hỏi xem trang {page + 1} hoặc thêm tên/mã, vai trò, trạng thái để lọc."
                      : string.Empty);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryFormatEmployeeSummaryResult(string result, out string responseText)
    {
        responseText = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (!TryGetPropertyIgnoreCase(root, "status", out var status) ||
                status.ValueKind != JsonValueKind.String ||
                !string.Equals(status.GetString(), "ok", StringComparison.OrdinalIgnoreCase) ||
                !TryGetPropertyIgnoreCase(root, "scope", out var scopeElement) ||
                scopeElement.ValueKind != JsonValueKind.String)
                return false;

            var scope = scopeElement.GetString();
            if (scope is not ("All" or "Team"))
                return false;
            var scopeLabel = scope == "All" ? "toàn hệ thống" : "trong phạm vi quản lý";

            if (TryGetPropertyIgnoreCase(root, "groupedByDepartment", out var groupedElement) &&
                groupedElement.ValueKind == JsonValueKind.True)
            {
                if (!TryGetPropertyIgnoreCase(root, "departments", out var departmentsElement) ||
                    departmentsElement.ValueKind != JsonValueKind.Array)
                    return false;

                var departments = new List<(string Name, int Count)>();
                foreach (var item in departmentsElement.EnumerateArray())
                {
                    if (!TryGetPropertyIgnoreCase(item, "departmentName", out var nameElement) ||
                        nameElement.ValueKind != JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(nameElement.GetString()) ||
                        !TryGetPropertyIgnoreCase(item, "count", out var countElement) ||
                        !countElement.TryGetInt32(out var count) ||
                        count < 0)
                        return false;

                    departments.Add((nameElement.GetString()!.Trim(), count));
                }

                var groupDescriptors = new List<string>();
                if (TryGetPropertyIgnoreCase(root, "role", out var groupRoleElement) &&
                    groupRoleElement.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(groupRoleElement.GetString()))
                    groupDescriptors.Add($"vai trò {groupRoleElement.GetString()}");
                if (TryGetPropertyIgnoreCase(root, "isActive", out var groupActiveElement) &&
                    groupActiveElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    groupDescriptors.Add(groupActiveElement.GetBoolean() ? "đang hoạt động" : "ngừng hoạt động");

                var filterLabel = groupDescriptors.Count == 0
                    ? string.Empty
                    : $" theo {string.Join(", ", groupDescriptors)}";
                responseText = string.Join("\n",
                    new[] { $"**Số lượng nhân viên{filterLabel} theo phòng ban ({scopeLabel})**" }
                    .Concat(departments.Select(item => $"- {item.Name}: {item.Count} nhân viên")));
                return true;
            }

            if (TryGetPropertyIgnoreCase(root, "filtered", out var filteredElement) &&
                filteredElement.ValueKind == JsonValueKind.True)
            {
                if (!TryGetPropertyIgnoreCase(root, "count", out var countElement) ||
                    !countElement.TryGetInt32(out var count) || count < 0)
                    return false;

                var descriptors = new List<string>();
                if (TryGetPropertyIgnoreCase(root, "departmentName", out var departmentElement) &&
                    departmentElement.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(departmentElement.GetString()))
                    descriptors.Add($"phòng {departmentElement.GetString()}");
                if (TryGetPropertyIgnoreCase(root, "role", out var roleElement) &&
                    roleElement.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(roleElement.GetString()))
                    descriptors.Add($"vai trò {roleElement.GetString()}");
                if (TryGetPropertyIgnoreCase(root, "isActive", out var activeFilterElement) &&
                    activeFilterElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    descriptors.Add(activeFilterElement.GetBoolean() ? "đang hoạt động" : "ngừng hoạt động");
                if (descriptors.Count == 0)
                    return false;

                responseText = string.Join("\n",
                    $"**Thống kê nhân sự theo {string.Join(", ", descriptors)} ({scopeLabel})**",
                    $"- Số nhân viên phù hợp: {count}");
                return true;
            }

            if (!TryGetPropertyIgnoreCase(root, "total", out var totalElement) ||
                !totalElement.TryGetInt32(out var total) ||
                !TryGetPropertyIgnoreCase(root, "active", out var activeElement) ||
                !activeElement.TryGetInt32(out var active) ||
                !TryGetPropertyIgnoreCase(root, "inactive", out var inactiveElement) ||
                !inactiveElement.TryGetInt32(out var inactive) ||
                !TryGetPropertyIgnoreCase(root, "activeManagers", out var managersElement) ||
                !managersElement.TryGetInt32(out var activeManagers))
                return false;
            if (total < 0 || active < 0 || inactive < 0 || activeManagers < 0 ||
                active > total || inactive != total - active || activeManagers > active)
                return false;

            var heading = scope == "All"
                ? "Thống kê nhân sự toàn hệ thống"
                : "Thống kê nhân sự trong phạm vi quản lý";
            responseText = string.Join("\n",
                $"**{heading}**",
                $"- Tổng số nhân viên: {total}",
                $"- Đang hoạt động: {active}",
                $"- Ngừng hoạt động: {inactive}",
                $"- Quản lý đang hoạt động: {activeManagers}");
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryFormatLeaveRequestSummaryResult(string result, out string responseText)
    {
        responseText = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (!TryGetPropertyIgnoreCase(root, "status", out var status) ||
                status.ValueKind != JsonValueKind.String ||
                !string.Equals(status.GetString(), "ok", StringComparison.OrdinalIgnoreCase) ||
                !TryGetPropertyIgnoreCase(root, "readScope", out var readScopeElement) ||
                readScopeElement.ValueKind != JsonValueKind.String ||
                !TryGetPropertyIgnoreCase(root, "decisionScope", out var decisionScopeElement) ||
                decisionScopeElement.ValueKind != JsonValueKind.String ||
                !TryGetPropertyIgnoreCase(root, "pending", out var pendingElement) ||
                !pendingElement.TryGetInt32(out var pending) ||
                pending < 0)
                return false;

            int? total = TryGetPropertyIgnoreCase(root, "total", out var totalElement) &&
                         totalElement.TryGetInt32(out var parsedTotal)
                ? parsedTotal
                : null;
            int? approved = TryGetPropertyIgnoreCase(root, "approved", out var approvedElement) &&
                            approvedElement.TryGetInt32(out var parsedApproved)
                ? parsedApproved
                : null;
            if ((total.HasValue && total.Value < 0) || (approved.HasValue && approved.Value < 0))
                return false;

            int? ReadCount(string propertyName) =>
                TryGetPropertyIgnoreCase(root, propertyName, out var value) &&
                value.ValueKind == JsonValueKind.Number &&
                value.TryGetInt32(out var parsed) && parsed >= 0
                    ? parsed
                    : null;

            var rejected = ReadCount("rejected");
            var cancelled = ReadCount("cancelled");
            var pendingEmployeeCount = ReadCount("pendingEmployeeCount");
            var approvedEmployeeCount = ReadCount("approvedEmployeeCount");
            var rejectedEmployeeCount = ReadCount("rejectedEmployeeCount");
            var cancelledEmployeeCount = ReadCount("cancelledEmployeeCount");
            var totalEmployeeCount = ReadCount("totalEmployeeCount");

            var readScope = readScopeElement.GetString();
            var decisionScope = decisionScopeElement.GetString();
            var readScopeLabel = readScope switch
            {
                "All" => "toàn hệ thống",
                "Team" => "trong phạm vi quản lý",
                "Self" => "cá nhân",
                _ => null
            };
            var decisionScopeLabel = decisionScope switch
            {
                "All" => "toàn hệ thống",
                "Team" => "trong phạm vi duyệt được cấp",
                _ => null
            };

            var hasFromDate = TryGetPropertyIgnoreCase(root, "fromDate", out var fromElement) &&
                              fromElement.ValueKind == JsonValueKind.String;
            var hasToDate = TryGetPropertyIgnoreCase(root, "toDate", out var toElement) &&
                            toElement.ValueKind == JsonValueKind.String;
            if (hasFromDate != hasToDate)
                return false;

            var heading = readScope == "All" && decisionScope == "All"
                ? "Thống kê đơn nghỉ toàn hệ thống"
                : "Thống kê đơn nghỉ trong phạm vi quyền hiện tại";
            if (hasFromDate)
            {
                if (!TryGetDateOnlyProperty(root, "fromDate", out var fromDate) ||
                    !TryGetDateOnlyProperty(root, "toDate", out var toDate) ||
                    toDate < fromDate)
                    return false;
                heading = $"Thống kê đơn nghỉ từ {FormatCalendarDate(fromDate)} đến {FormatCalendarDate(toDate)}";
            }

            var hasStatusFilter = TryGetPropertyIgnoreCase(root, "statusFilter", out var statusFilterElement) &&
                                  statusFilterElement.ValueKind == JsonValueKind.String &&
                                  !string.IsNullOrWhiteSpace(statusFilterElement.GetString());
            if (hasStatusFilter)
            {
                var statusFilter = statusFilterElement.GetString();
                string metric;
                string scopeLabel;
                int count;
                int? employeeCount;
                string employeeMetric;
                switch (statusFilter)
                {
                    case "Pending":
                        if (decisionScopeLabel is null)
                            return false;
                        metric = "Đơn đang chờ duyệt";
                        employeeMetric = "Nhân viên có đơn đang chờ duyệt (không trùng)";
                        scopeLabel = decisionScopeLabel;
                        count = pending;
                        employeeCount = pendingEmployeeCount;
                        break;
                    case "Approved":
                        if (approved is null || readScopeLabel is null)
                            return false;
                        metric = "Đơn đã duyệt";
                        employeeMetric = "Nhân viên có đơn đã duyệt (không trùng)";
                        scopeLabel = readScopeLabel;
                        count = approved.Value;
                        employeeCount = approvedEmployeeCount;
                        break;
                    case "Rejected":
                        if (rejected is null || readScopeLabel is null)
                            return false;
                        metric = "Đơn đã từ chối";
                        employeeMetric = "Nhân viên có đơn bị từ chối (không trùng)";
                        scopeLabel = readScopeLabel;
                        count = rejected.Value;
                        employeeCount = rejectedEmployeeCount;
                        break;
                    case "Cancelled":
                        if (cancelled is null || readScopeLabel is null)
                            return false;
                        metric = "Đơn đã hủy";
                        employeeMetric = "Nhân viên có đơn đã hủy (không trùng)";
                        scopeLabel = readScopeLabel;
                        count = cancelled.Value;
                        employeeCount = cancelledEmployeeCount;
                        break;
                    default:
                        return false;
                }

                var lines = new List<string>
                {
                    $"**{heading}**",
                    $"- {metric}: {count} ({scopeLabel})"
                };
                if (employeeCount.HasValue)
                    lines.Add($"- {employeeMetric}: {employeeCount.Value} ({scopeLabel})");
                responseText = string.Join("\n", lines);
                return true;
            }

            var summaryLines = new List<string> { $"**{heading}**" };
            if (total.HasValue && readScopeLabel is not null)
                summaryLines.Add($"- Tổng số đơn: {total.Value} ({readScopeLabel})");
            if (decisionScopeLabel is not null)
                summaryLines.Add($"- Đơn đang chờ duyệt: {pending} ({decisionScopeLabel})");
            if (approved.HasValue && readScopeLabel is not null)
                summaryLines.Add($"- Đơn đã duyệt: {approved.Value} ({readScopeLabel})");
            if (rejected.HasValue && readScopeLabel is not null)
                summaryLines.Add($"- Đơn đã từ chối: {rejected.Value} ({readScopeLabel})");
            if (cancelled.HasValue && readScopeLabel is not null)
                summaryLines.Add($"- Đơn đã hủy: {cancelled.Value} ({readScopeLabel})");
            if (totalEmployeeCount.HasValue)
                summaryLines.Add($"- Nhân viên có ít nhất một đơn nghỉ (không trùng): {totalEmployeeCount.Value} ({readScopeLabel ?? decisionScopeLabel})");
            if (pendingEmployeeCount.HasValue && decisionScopeLabel is not null)
                summaryLines.Add($"- Nhân viên có đơn đang chờ duyệt (không trùng): {pendingEmployeeCount.Value} ({decisionScopeLabel})");
            if (approvedEmployeeCount.HasValue && readScopeLabel is not null)
                summaryLines.Add($"- Nhân viên có đơn đã duyệt (không trùng): {approvedEmployeeCount.Value} ({readScopeLabel})");
            if (rejectedEmployeeCount.HasValue && readScopeLabel is not null)
                summaryLines.Add($"- Nhân viên có đơn bị từ chối (không trùng): {rejectedEmployeeCount.Value} ({readScopeLabel})");
            if (cancelledEmployeeCount.HasValue && readScopeLabel is not null)
                summaryLines.Add($"- Nhân viên có đơn đã hủy (không trùng): {cancelledEmployeeCount.Value} ({readScopeLabel})");
            if (summaryLines.Count == 1)
                return false;

            responseText = string.Join("\n", summaryLines);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryFormatEmployeeLeaveRequestsResult(string result, out string responseText)
    {
        responseText = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (!TryGetPropertyIgnoreCase(root, "status", out var status) ||
                status.ValueKind != JsonValueKind.String ||
                !string.Equals(status.GetString(), "ok", StringComparison.OrdinalIgnoreCase) ||
                !TryGetPropertyIgnoreCase(root, "requests", out var requests) ||
                requests.ValueKind != JsonValueKind.Array ||
                !TryGetPropertyIgnoreCase(root, "returnedCount", out var returnedElement) ||
                !returnedElement.TryGetInt32(out var returnedCount) ||
                returnedCount < 0 ||
                returnedCount != requests.GetArrayLength())
                return false;

            var hasEmployee = TryGetPropertyIgnoreCase(root, "employee", out var employee);
            if (hasEmployee && employee.ValueKind != JsonValueKind.Object)
                return false;

            static string ReadString(JsonElement item, string name, string fallback = "Chưa có dữ liệu") =>
                TryGetPropertyIgnoreCase(item, name, out var value) &&
                value.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(value.GetString())
                    ? value.GetString()!.Trim()
                    : fallback;

            var lines = new List<string>();
            if (hasEmployee)
            {
                var employeeName = ReadString(employee, "fullName");
                var employeeCode = ReadString(employee, "code");
                var employeeEmail = ReadString(employee, "email");
                var employeeRole = ReadString(employee, "role");
                var department = ReadString(employee, "departmentName");
                var manager = ReadString(employee, "managerName");
                var hireDate = ReadString(employee, "hireDate");
                if (DateOnly.TryParseExact(
                        hireDate,
                        "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var parsedHireDate))
                    hireDate = FormatCalendarDate(parsedHireDate);

                var isActive = TryGetPropertyIgnoreCase(employee, "isActive", out var activeElement) &&
                               activeElement.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                               activeElement.GetBoolean();

                lines.Add("**Thông tin nhân viên**");
                lines.Add($"- Họ tên: {employeeName}");
                lines.Add($"- Mã nhân viên: {employeeCode}");
                lines.Add($"- Email: {employeeEmail}");
                lines.Add($"- Vai trò: {employeeRole}");
                lines.Add($"- Phòng ban: {department}");
                lines.Add($"- Quản lý trực tiếp: {manager}");
                lines.Add($"- Ngày vào làm: {hireDate}");
                lines.Add($"- Trạng thái: {(isActive ? "Đang hoạt động" : "Ngừng hoạt động")}");
            }

            var totalCount = TryGetPropertyIgnoreCase(root, "totalCount", out var totalElement) &&
                             totalElement.TryGetInt32(out var parsedTotal) &&
                             parsedTotal >= returnedCount
                ? parsedTotal
                : returnedCount;
            var recent = TryGetPropertyIgnoreCase(root, "filters", out var filters) &&
                         filters.ValueKind == JsonValueKind.Object &&
                         TryGetPropertyIgnoreCase(filters, "recent", out var recentElement) &&
                         recentElement.ValueKind == JsonValueKind.True;

            if (lines.Count > 0)
                lines.Add(string.Empty);
            lines.Add(recent
                ? $"**Đơn nghỉ gần đây** ({returnedCount}/{totalCount})"
                : $"**Các đơn nghỉ theo bộ lọc** ({returnedCount}/{totalCount})");

            if (returnedCount == 0)
            {
                lines.Add("- Không tìm thấy đơn nghỉ phù hợp.");
                responseText = string.Join("\n", lines);
                return true;
            }

            var index = 0;
            foreach (var item in requests.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !TryGetDateOnlyProperty(item, "startDate", out var startDate) ||
                    !TryGetDateOnlyProperty(item, "endDate", out var endDate) ||
                    endDate < startDate ||
                    !TryGetDecimalProperty(item, "workingDays", out var workingDays))
                    return false;

                var requestStatus = ReadString(item, "status", string.Empty);
                var statusLabel = requestStatus switch
                {
                    "Pending" => "Đang chờ duyệt",
                    "Approved" => "Đã duyệt",
                    "Rejected" => "Đã từ chối",
                    "Cancelled" => "Đã hủy",
                    _ => null
                };
                if (statusLabel is null || workingDays < 0)
                    return false;

                var leaveType = ReadString(item, "leaveType");
                var reason = ReadString(item, "reason", "Không có ghi chú");
                if (reason.Length > 120)
                    reason = string.Concat(reason.AsSpan(0, 117), "...");
                var period = startDate == endDate
                    ? FormatCalendarDate(startDate)
                    : $"{FormatCalendarDate(startDate)} – {FormatCalendarDate(endDate)}";
                lines.Add($"{++index}. {leaveType}: {period} ({FormatBalance(workingDays)} ngày làm việc) — {statusLabel}. Lý do: {reason}");
            }

            var mayHaveMore = TryGetPropertyIgnoreCase(root, "mayHaveMore", out var moreElement) &&
                              moreElement.ValueKind == JsonValueKind.True;
            if (mayHaveMore)
            {
                var remainingCount = Math.Max(0, totalCount - returnedCount);
                lines.Add(recent
                    ? $"- Còn {remainingCount} đơn khác; danh sách giới hạn ở {returnedCount} đơn gần đây nhất."
                    : $"- Còn {remainingCount} đơn phù hợp khác; kết quả hiện tại giới hạn ở {returnedCount} đơn.");
            }

            responseText = string.Join("\n", lines);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryFormatEmployeeInformationResult(string result, out string responseText)
    {
        responseText = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (!TryGetPropertyIgnoreCase(root, "status", out var status) ||
                status.ValueKind != JsonValueKind.String)
                return false;

            var statusValue = status.GetString();
            if (string.Equals(statusValue, "not_found", StringComparison.OrdinalIgnoreCase))
            {
                responseText = TryGetPropertyIgnoreCase(root, "message", out var notFoundMessage) &&
                               notFoundMessage.ValueKind == JsonValueKind.String
                    ? notFoundMessage.GetString() ?? "Không tìm thấy nhân viên phù hợp."
                    : "Không tìm thấy nhân viên phù hợp trong phạm vi được phép.";
                return true;
            }
            if (string.Equals(statusValue, "ambiguous", StringComparison.OrdinalIgnoreCase))
            {
                var candidates = new List<string>();
                if (TryGetPropertyIgnoreCase(root, "candidates", out var items) && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray())
                    {
                        if (!TryGetPropertyIgnoreCase(item, "fullName", out var name) || name.ValueKind != JsonValueKind.String)
                            continue;
                        var code = TryGetPropertyIgnoreCase(item, "code", out var codeValue) && codeValue.ValueKind == JsonValueKind.String
                            ? codeValue.GetString() : null;
                        candidates.Add($"{name.GetString()} (Mã nhân viên: {code})");
                        if (candidates.Count == 10) break;
                    }
                }
                responseText = candidates.Count == 0
                    ? "Có nhiều nhân viên phù hợp. Vui lòng cung cấp mã nhân viên để phân biệt."
                    : "Có nhiều nhân viên phù hợp. Vui lòng chọn đúng nhân viên:\n" + string.Join("\n", candidates.Select((value, index) => $"{index + 1}. {value}"));
                return true;
            }

            if (!string.Equals(statusValue, "ok", StringComparison.OrdinalIgnoreCase) ||
                !TryGetPropertyIgnoreCase(root, "employee", out var employee) ||
                employee.ValueKind != JsonValueKind.Object)
                return false;

            string Read(string name) =>
                TryGetPropertyIgnoreCase(employee, name, out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() ?? "Chưa có dữ liệu"
                    : "Chưa có dữ liệu";

            var active = TryGetPropertyIgnoreCase(employee, "isActive", out var activeValue) &&
                         activeValue.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                         activeValue.GetBoolean();
            responseText = string.Join("\n",
                "**Thông tin nhân viên**",
                $"- Họ tên: {Read("fullName")}",
                $"- Mã nhân viên: {Read("code")}",
                $"- Email: {Read("email")}",
                $"- Vai trò: {Read("role")}",
                $"- Phòng ban: {Read("departmentName")}",
                $"- Quản lý trực tiếp: {Read("managerName")}",
                $"- Ngày vào làm: {Read("hireDate")}",
                $"- Trạng thái: {(active ? "Đang hoạt động" : "Ngừng hoạt động")}");
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryGetPlainToolText(string result, out string text)
    {
        text = result.Trim();
        if (text.Length == 0)
        {
            return false;
        }

        // Không bao giờ hiển thị JSON thô hoặc payload kỹ thuật như câu trả lời cho người dùng.
        try
        {
            using var document = JsonDocument.Parse(text);
            return false;
        }
        catch (JsonException)
        {
            return true;
        }
    }

    internal static bool TryFormatCalendarResult(string result, out string responseText)
    {
        responseText = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !TryGetPropertyIgnoreCase(root, "status", out var status) ||
                status.ValueKind != JsonValueKind.String ||
                !string.Equals(status.GetString(), "ok", StringComparison.OrdinalIgnoreCase) ||
                !TryGetDateOnlyProperty(root, "startDate", out var startDate) ||
                !TryGetDateOnlyProperty(root, "endDate", out var endDate) ||
                !TryGetDecimalProperty(root, "workingDays", out var workingDays) ||
                !TryGetPropertyIgnoreCase(root, "overlapping", out var overlapping) ||
                overlapping.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var isSingleDay = startDate == endDate;
            var period = isSingleDay
                ? FormatCalendarDate(startDate)
                : $"từ {FormatCalendarDate(startDate)} đến {FormatCalendarDate(endDate)}";

            var sentences = new List<string>();
            if (workingDays == 0)
            {
                var reasons = new HashSet<string>(StringComparer.Ordinal);
                if (TryGetPropertyIgnoreCase(root, "nonWorkingDays", out var nonWorkingDays) &&
                    nonWorkingDays.ValueKind == JsonValueKind.Array)
                {
                    foreach (var nonWorkingDay in nonWorkingDays.EnumerateArray())
                    {
                        if (nonWorkingDay.ValueKind == JsonValueKind.Object &&
                            TryGetPropertyIgnoreCase(nonWorkingDay, "reason", out var reason) &&
                            reason.ValueKind == JsonValueKind.String)
                        {
                            var description = reason.GetString() switch
                            {
                                "HRHoliday" => "ngày nghỉ lễ theo lịch HR",
                                "Weekend" => "ngày cuối tuần",
                                _ => null
                            };
                            if (description is not null)
                            {
                                reasons.Add(description);
                            }
                        }
                    }
                }

                var reasonText = reasons.Count switch
                {
                    1 => $" ({reasons.Single()})",
                    > 1 => $" ({string.Join(" và ", reasons.OrderBy(value => value, StringComparer.Ordinal))})",
                    _ => " theo lịch HR"
                };
                sentences.Add(isSingleDay
                    ? $"Theo lịch HR, ngày {period} không phải ngày làm việc{reasonText}."
                    : $"Theo lịch HR, khoảng {period} không có ngày làm việc{reasonText}.");
            }
            else
            {
                sentences.Add(isSingleDay
                    ? $"Theo lịch HR, ngày {period} là ngày làm việc."
                    : $"Theo lịch HR, khoảng {period} có {FormatBalance(workingDays)} ngày làm việc.");

                if (TryGetPropertyIgnoreCase(root, "nonWorkingDays", out var nonWorkingDays) &&
                    nonWorkingDays.ValueKind == JsonValueKind.Array)
                {
                    var details = new List<string>();
                    foreach (var nonWorkingDay in nonWorkingDays.EnumerateArray())
                    {
                        if (nonWorkingDay.ValueKind != JsonValueKind.Object ||
                            !TryGetDateOnlyProperty(nonWorkingDay, "date", out var nonWorkingDate) ||
                            !TryGetPropertyIgnoreCase(nonWorkingDay, "reason", out var nonWorkingReason) ||
                            nonWorkingReason.ValueKind != JsonValueKind.String)
                            return false;

                        var description = nonWorkingReason.GetString() switch
                        {
                            "HRHoliday" => "ngày nghỉ lễ theo lịch HR",
                            "Weekend" => "ngày cuối tuần",
                            _ => null
                        };
                        if (description is null)
                            return false;

                        details.Add($"{FormatCalendarDate(nonWorkingDate)} ({description})");
                    }

                    if (details.Count > 0)
                        sentences.Add($"Ngày không làm việc trong khoảng: {string.Join(", ", details)}.");
                }
            }

            foreach (var item in overlapping.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !TryGetDateOnlyProperty(item, "startDate", out var overlapStart) ||
                    !TryGetDateOnlyProperty(item, "endDate", out var overlapEnd) ||
                    !TryGetPropertyIgnoreCase(item, "status", out var overlapStatus) ||
                    overlapStatus.ValueKind != JsonValueKind.String)
                {
                    return false;
                }

                var overlapPeriod = overlapStart == overlapEnd
                    ? FormatCalendarDate(overlapStart)
                    : $"từ {FormatCalendarDate(overlapStart)} đến {FormatCalendarDate(overlapEnd)}";
                var statusText = overlapStatus.GetString() switch
                {
                    "Pending" => "Có đơn nghỉ đang chờ duyệt",
                    "Approved" => "Có đơn nghỉ đã được duyệt",
                    _ => null
                };
                if (statusText is null)
                {
                    return false;
                }

                sentences.Add(overlapStatus.GetString() == "Pending"
                    ? $"{statusText} trùng khoảng ngày {overlapPeriod}; đơn đang chờ duyệt chưa đồng nghĩa với việc đã được chấp thuận."
                    : $"{statusText} trùng khoảng ngày {overlapPeriod}.");
            }

            responseText = string.Join(" ", sentences);
            return responseText.Length > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryFormatLeaveWindowResult(string result, out string responseText)
    {
        responseText = string.Empty;
        if (!TryFormatCalendarResult(result, out var calendarText))
            return false;

        try
        {
            using var document = JsonDocument.Parse(result);
            if (!TryGetDateOnlyProperty(document.RootElement, "returnDate", out var returnDate))
                return false;

            responseText = $"{calendarText} Ngày làm việc quay lại dự kiến: {FormatCalendarDate(returnDate)}.";
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryFormatOverlappingLeaveWindow(string result, out string responseText)
    {
        responseText = string.Empty;
        if (!TryFormatCalendarResult(result, out var formatted))
            return false;

        try
        {
            using var document = JsonDocument.Parse(result);
            if (!TryGetPropertyIgnoreCase(document.RootElement, "overlapping", out var overlapping) ||
                overlapping.ValueKind != JsonValueKind.Array ||
                overlapping.GetArrayLength() == 0)
                return false;

            responseText = formatted;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryGetDateOnlyProperty(
        JsonElement element,
        string propertyName,
        out DateOnly value)
    {
        value = default;
        return TryGetPropertyIgnoreCase(element, propertyName, out var property) &&
               property.ValueKind == JsonValueKind.String &&
               DateOnly.TryParseExact(
                   property.GetString(),
                   "yyyy-MM-dd",
                   CultureInfo.InvariantCulture,
                   DateTimeStyles.None,
                   out value);
    }

    internal static string FormatCalendarDate(DateOnly date) =>
        date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    internal static bool TryGetDecimalProperty(JsonElement element, string propertyName, out decimal value)
    {
        value = default;
        if (!TryGetPropertyIgnoreCase(element, propertyName, out var property))
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.Number)
        {
            return property.TryGetDecimal(out value);
        }

        return property.ValueKind == JsonValueKind.String &&
               decimal.TryParse(
                   property.GetString(),
                   NumberStyles.Number,
                   CultureInfo.InvariantCulture,
                   out value);
    }

    internal static string DescribePayloadShape(string result)
    {
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            var shape = root.ValueKind == JsonValueKind.Object
                ? string.Join(",", root.EnumerateObject().Select(property => property.Name).Take(20))
                : root.ValueKind.ToString();
            return $"root=[{shape}]";
        }
        catch (JsonException)
        {
            return $"non-json length={result.Length}";
        }
    }

    internal static string FormatBalance(decimal value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture);

    internal static string ToolError(string code, string message) =>
        AgentToolEnvelope.Error(
            code,
            message,
            AgentToolEnvelope.IsRetryableCode(code));

}
