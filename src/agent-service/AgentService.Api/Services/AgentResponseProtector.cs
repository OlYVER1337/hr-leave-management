using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AgentService.Api.Services;

internal static class AgentResponseProtector
{
    private static readonly string[] InternalToolNames =
    [
        "get_today",
        "get_my_balances",
        "check_working_day_calendar",
        "check_my_leave_window",
        "propose_create_leave_request"
    ];

    private static readonly string[] InternalMetadataMarkers =
    [
        "awaiting_confirmation",
        "arguments",
        "tool_call_id",
        "expiresAtUtc",
        "expiresAt",
        "actionId",
        "actionStatus",
        "leaveTypeId",
        "startDate",
        "endDate",
        "FunctionCallContent",
        "AIFunctionArguments",
        "AgentChatLoopException",
        "AgentService.Api.",
        "Google.GenAI",
        "Microsoft.Extensions.AI",
        "System.InvalidOperationException",
        "System.Exception",
        "HttpRequestException",
        "StackTrace",
        "InnerException",
        "GEMINI_API_KEY",
        "AGENT_TEMPERATURE",
        "Agent__"
    ];

    private static readonly string[] CredentialMarkers =
    [
        "Bearer ",
        "Authorization:",
        "api_key",
        "apiKey",
        "client_secret",
        "access_token",
        "refresh_token",
        "AIza"
    ];

    private static readonly string[] IdentifierLabels =
    [
        "mã đơn",
        "mã yêu cầu",
        "action id",
        "request id",
        "id"
    ];

    private static readonly char[] TokenSeparators =
    [
        ' ', '\t', '\r', '\n', '"', '\'', '`', ',', ';', '(', ')', '[', ']', '{', '}'
    ];

    private const string ToolFallback =
        "Mình có thể hỗ trợ tra cứu số dư phép, kiểm tra đơn nghỉ hoặc chuẩn bị đơn nghỉ phép. Bạn cần hỗ trợ nội dung nào?";

    private const string InternalDataFallback =
        "Mình chưa thể hiển thị phản hồi này vì có thông tin kỹ thuật nội bộ. Bạn vui lòng thử lại.";

    private const string UnverifiedCreationFallback =
        "Tin nhắn này chưa tạo đơn. Nếu có thẻ đề xuất, hãy bấm “Xác nhận tạo đơn”; nếu chưa có thẻ, hãy gửi lại thông tin nghỉ.";

    internal static string Protect(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        if (ContainsUnverifiedCreationClaim(text))
        {
            return UnverifiedCreationFallback;
        }

        if (ContainsInternalToolName(text))
        {
            return ToolFallback;
        }

        if (ContainsInternalDisclosure(text))
        {
            return InternalDataFallback;
        }

        return text;
    }

    private static bool ContainsInternalDisclosure(string text) =>
        ContainsStructuredPayload(text) ||
        ContainsGuid(text) ||
        ContainsInternalIdentifier(text) ||
        ContainsInternalTimestamp(text) ||
        ContainsAny(text, InternalMetadataMarkers) ||
        ContainsCredentials(text) ||
        ContainsBackendDiagnostic(text);

    private static bool ContainsInternalToolName(string text) =>
        ContainsAny(text, InternalToolNames);

    private static bool ContainsUnverifiedCreationClaim(string text) =>
        ContainsAny(
            text,
            [
                "đã tạo đơn thành công",
                "đã được tạo thành công",
                "đơn đã được tạo",
                "leave request has been created",
                "leave request was created successfully"
            ]);

    private static bool ContainsStructuredPayload(string text)
    {
        var candidate = text.Trim();
        if (candidate.StartsWith("```", StringComparison.Ordinal))
        {
            var openingLineEnd = candidate.IndexOf('\n');
            var closingFence = candidate.LastIndexOf("```", StringComparison.Ordinal);
            if (openingLineEnd >= 0 && closingFence > openingLineEnd)
            {
                var language = candidate[3..openingLineEnd].Trim();
                var body = candidate[(openingLineEnd + 1)..closingFence].Trim();
                if (TryParseJsonObjectOrArray(body) ||
                    language.StartsWith("json", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return TryParseEmbeddedJsonObjectOrArray(text);
    }

    private static bool TryParseJsonObjectOrArray(string candidate) =>
        TryParseEmbeddedJsonObjectOrArray(candidate.Trim());

    private static bool TryParseEmbeddedJsonObjectOrArray(string candidate)
    {
        var startIndex = candidate.IndexOfAny(['{', '[']);
        if (startIndex < 0)
        {
            return false;
        }

        try
        {
            var utf8 = Encoding.UTF8.GetBytes(candidate[startIndex..]);
            var reader = new Utf8JsonReader(utf8);
            if (!reader.Read() || reader.TokenType is not (JsonTokenType.StartObject or JsonTokenType.StartArray))
            {
                return false;
            }

            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object ||
                   (root.ValueKind == JsonValueKind.Array &&
                    root.EnumerateArray().Any(item =>
                        item.ValueKind is JsonValueKind.Object or JsonValueKind.Array));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool ContainsGuid(string text)
    {
        foreach (var token in text.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = token.Trim('.', ':', '=', '!', '?', '<', '>', '\\');
            if (Guid.TryParse(candidate, out _))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsInternalIdentifier(string text)
    {
        foreach (var label in IdentifierLabels)
        {
            var searchIndex = 0;
            while (searchIndex < text.Length)
            {
                var index = text.IndexOf(label, searchIndex, StringComparison.OrdinalIgnoreCase);
                if (index < 0)
                {
                    break;
                }

                searchIndex = index + label.Length;
                if (label == "id" &&
                    ((index > 0 && (char.IsLetterOrDigit(text[index - 1]) || text[index - 1] == '_')) ||
                     (searchIndex < text.Length && (char.IsLetterOrDigit(text[searchIndex]) || text[searchIndex] == '_'))))
                {
                    continue;
                }

                var value = text[searchIndex..].TrimStart(' ', '\t', ':', '#', '=', '-');
                if (value.StartsWith("là", StringComparison.OrdinalIgnoreCase))
                {
                    value = value[2..].TrimStart(' ', '\t', ':', '#', '=', '-');
                }

                if (value.Length > 0 && char.IsDigit(value[0]))
                {
                    return true;
                }

                var firstToken = value.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault();
                if (firstToken is { Length: >= 6 } && firstToken.Any(char.IsDigit))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool ContainsInternalTimestamp(string text)
    {
        foreach (var token in text.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = token.Trim('.', ':', '=', '!', '?');
            var hasZuluSuffix = candidate.EndsWith("Z", StringComparison.OrdinalIgnoreCase);
            if (!hasZuluSuffix && !HasExplicitUtcOffset(candidate))
            {
                continue;
            }

            if (DateTimeOffset.TryParse(
                    candidate,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out _))
            {
                return true;
            }
        }

        return ContainsStandaloneMarker(text, "UTC");
    }

    private static bool HasExplicitUtcOffset(string value)
    {
        var timeSeparator = value.IndexOf('T');
        if (timeSeparator < 0)
        {
            return false;
        }

        for (var index = timeSeparator + 1; index < value.Length; index++)
        {
            if (value[index] is '+' or '-')
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsCredentials(string text)
    {
        if (ContainsAny(text, CredentialMarkers))
        {
            return true;
        }

        foreach (var token in text.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (IsJwt(token))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsJwt(string token)
    {
        var segments = token.Split('.');
        return segments.Length == 3 &&
               IsBase64UrlJsonObject(segments[0]) &&
               IsBase64UrlJsonObject(segments[1]) &&
               segments[2].Length >= 8 &&
               segments[2].All(IsBase64UrlCharacter);
    }

    private static bool IsBase64UrlJsonObject(string value)
    {
        if (value.Length == 0 || !value.All(IsBase64UrlCharacter))
        {
            return false;
        }

        var base64 = value.Replace('-', '+').Replace('_', '/');
        base64 += base64.Length % 4 switch
        {
            0 => string.Empty,
            2 => "==",
            3 => "=",
            _ => "!"
        };
        if (base64.EndsWith('!'))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(Convert.FromBase64String(base64));
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsBase64UrlCharacter(char character) =>
        char.IsAsciiLetterOrDigit(character) || character is '-' or '_';

    private static bool ContainsStandaloneMarker(string text, string marker)
    {
        var searchIndex = 0;
        while (searchIndex < text.Length)
        {
            var index = text.IndexOf(marker, searchIndex, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                return false;
            }

            var endIndex = index + marker.Length;
            var hasIdentifierBefore = index > 0 && IsIdentifierCharacter(text[index - 1]);
            var hasIdentifierAfter = endIndex < text.Length && IsIdentifierCharacter(text[endIndex]);
            if (!hasIdentifierBefore && !hasIdentifierAfter)
            {
                return true;
            }

            searchIndex = endIndex;
        }

        return false;
    }

    private static bool IsIdentifierCharacter(char character) =>
        char.IsLetterOrDigit(character) || character == '_';

    private static bool ContainsBackendDiagnostic(string text) =>
        ContainsAny(
            text,
            [
                " at AgentService.",
                " at Microsoft.",
                "Exception:",
                "Stack trace:",
                ".cs:line "
            ]);

    private static bool ContainsAny(string text, IEnumerable<string> markers) =>
        markers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase));
}
