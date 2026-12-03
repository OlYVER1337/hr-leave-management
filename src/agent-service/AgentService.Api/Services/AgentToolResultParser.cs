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
        out AgentPendingActionCard? pendingAction)
    {
        pendingAction = null;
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
            {
                return false;
            }

            pendingAction = new AgentPendingActionCard(
                id,
                summaryElement.GetString() ?? string.Empty,
                expiry,
                actionStatusElement.GetString() ?? "Pending");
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

    internal static bool TryFormatBalanceResult(string result, out string responseText)
    {
        responseText = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !TryGetPropertyIgnoreCase(root, "status", out var status) ||
                status.ValueKind != JsonValueKind.String ||
                !TryGetInt32Property(root, "year", out var year))
            {
                return false;
            }

            if (string.Equals(status.GetString(), "no_data", StringComparison.OrdinalIgnoreCase))
            {
                responseText = $"Năm {year} chưa có dữ liệu số dư phép của bạn.";
                return true;
            }

            if (!string.Equals(status.GetString(), "ok", StringComparison.OrdinalIgnoreCase) ||
                !TryGetPropertyIgnoreCase(root, "balances", out var balances) ||
                balances.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var lines = new List<string>();
            foreach (var balance in balances.EnumerateArray())
            {
                if (balance.ValueKind != JsonValueKind.Object ||
                    !TryGetLeaveTypeName(balance, out var leaveTypeName) ||
                    !TryGetDecimalProperty(balance, "available", out var availableDays) ||
                    !TryGetDecimalProperty(balance, "entitled", out var entitledDays) ||
                    !TryGetDecimalProperty(balance, "used", out var usedDays) ||
                    !TryGetDecimalProperty(balance, "pending", out var pendingDays))
                {
                    return false;
                }

                lines.Add(
                    $"{leaveTypeName}: còn {FormatBalance(availableDays)} ngày " +
                    $"(được cấp {FormatBalance(entitledDays)}, đã dùng {FormatBalance(usedDays)}, " +
                    $"đang chờ {FormatBalance(pendingDays)})");
            }

            responseText = lines.Count == 0
                ? $"Năm {year} chưa có dữ liệu số dư phép của bạn."
                : $"Năm {year}, số dư phép của bạn: {string.Join("; ", lines)}.";
            return true;
        }
        catch (JsonException)
        {
            return false;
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

    internal static bool TryGetLeaveTypeName(JsonElement balance, out string name)
    {
        foreach (var propertyName in new[] { "leaveType", "leaveTypeName", "typeName" })
        {
            if (!TryGetPropertyIgnoreCase(balance, propertyName, out var value))
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(value.GetString()))
            {
                name = value.GetString()!.Trim();
                return true;
            }

            if (value.ValueKind == JsonValueKind.Object &&
                (TryGetPropertyIgnoreCase(value, "name", out var nestedName) ||
                 TryGetPropertyIgnoreCase(value, "displayName", out nestedName)) &&
                nestedName.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(nestedName.GetString()))
            {
                name = nestedName.GetString()!.Trim();
                return true;
            }
        }

        name = string.Empty;
        return false;
    }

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

    internal static bool TryGetInt32Property(JsonElement element, string propertyName, out int value)
    {
        value = default;
        if (!TryGetPropertyIgnoreCase(element, propertyName, out var property))
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.Number)
        {
            return property.TryGetInt32(out value);
        }

        return property.ValueKind == JsonValueKind.String &&
               int.TryParse(property.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    internal static string DescribePayloadShape(string result)
    {
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            var rootFields = root.ValueKind == JsonValueKind.Object
                ? string.Join(",", root.EnumerateObject().Select(property => property.Name).Take(20))
                : root.ValueKind.ToString();
            var balanceFields = string.Empty;
            if (root.ValueKind == JsonValueKind.Object &&
                TryGetPropertyIgnoreCase(root, "balances", out var balances) &&
                balances.ValueKind == JsonValueKind.Array &&
                balances.GetArrayLength() > 0 &&
                balances[0].ValueKind == JsonValueKind.Object)
            {
                balanceFields = string.Join(",", balances[0].EnumerateObject().Select(property => property.Name).Take(20));
            }

            return $"root=[{rootFields}]; balance=[{balanceFields}]";
        }
        catch (JsonException)
        {
            return $"non-json length={result.Length}";
        }
    }

    internal static string FormatBalance(decimal value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture);

    internal static string ToolError(string code, string message) =>
        JsonSerializer.Serialize(new { status = "error", code, message });


}
