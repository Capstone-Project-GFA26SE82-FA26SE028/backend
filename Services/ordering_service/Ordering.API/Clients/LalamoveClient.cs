using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Ordering.BLL.Interfaces;
using Ordering.Common.Exceptions;
using Ordering.Common.Settings;

namespace Ordering.API.Clients;

public sealed class LalamoveClient(
    HttpClient http,
    IOptionsMonitor<LalamoveSettings> settings,
    TimeProvider clock,
    ILogger<LalamoveClient> logger) : ILalamoveClient
{
    public bool IsConfigured => settings.CurrentValue.IsConfigured;

    public async Task<LalamoveQuotationResult> GetQuotationAsync(
        LalamoveStop pickup,
        LalamoveStop dropoff,
        string? serviceType,
        CancellationToken ct)
    {
        var current = RequireSettings();
        var effectiveServiceType = string.IsNullOrWhiteSpace(serviceType)
            ? current.ServiceType
            : serviceType.Trim().ToUpperInvariant();
        var payload = new
        {
            data = new
            {
                serviceType = effectiveServiceType,
                language = string.IsNullOrWhiteSpace(current.Language) ? "vi_VN" : current.Language,
                stops = new[]
                {
                    new
                    {
                        coordinates = new
                        {
                            lat = pickup.Latitude.ToString("0.######", CultureInfo.InvariantCulture),
                            lng = pickup.Longitude.ToString("0.######", CultureInfo.InvariantCulture)
                        },
                        address = pickup.Address
                    },
                    new
                    {
                        coordinates = new
                        {
                            lat = dropoff.Latitude.ToString("0.######", CultureInfo.InvariantCulture),
                            lng = dropoff.Longitude.ToString("0.######", CultureInfo.InvariantCulture)
                        },
                        address = dropoff.Address
                    }
                }
            }
        };

        using var document = await SendAsync(HttpMethod.Post, "/v3/quotations", payload, current, ct);
        var data = GetDataElement(document.RootElement);
        var quotationId = ReadRequiredString(data, "quotationId");
        var resolvedServiceType = ReadOptionalString(data, "serviceType") ?? effectiveServiceType;
        var expiresAt = ReadOptionalDateTimeOffset(data, "expiresAt") ?? clock.GetUtcNow().AddMinutes(5);

        var price = data.TryGetProperty("priceBreakdown", out var breakdown) ? breakdown : default;
        var fee = ReadDecimal(price, "total")
            ?? throw new OrderingException(502, "Phản hồi báo giá từ Lalamove thiếu thông tin phí giao hàng.");
        var currency = ReadOptionalString(price, "currency") ?? "VND";

        string pickupStopId = "";
        string dropoffStopId = "";
        if (data.TryGetProperty("stops", out var stops) && stops.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var stop in stops.EnumerateArray())
            {
                var stopId = ReadOptionalString(stop, "stopId") ?? "";
                if (index == 0)
                {
                    pickupStopId = stopId;
                }
                else if (index == 1)
                {
                    dropoffStopId = stopId;
                }

                index++;
            }
        }

        if (string.IsNullOrWhiteSpace(pickupStopId) || string.IsNullOrWhiteSpace(dropoffStopId))
        {
            throw new OrderingException(502, "Phản hồi báo giá từ Lalamove thiếu mã điểm dừng.");
        }

        int? distanceMeters = null;
        if (data.TryGetProperty("distance", out var distance)
            && distance.ValueKind == JsonValueKind.Object
            && ReadDecimal(distance, "value") is { } distanceValue)
        {
            var unit = ReadOptionalString(distance, "unit");
            distanceMeters = string.Equals(unit, "km", StringComparison.OrdinalIgnoreCase)
                ? (int)decimal.Round(distanceValue * 1000m, 0, MidpointRounding.AwayFromZero)
                : (int)decimal.Round(distanceValue, 0, MidpointRounding.AwayFromZero);
        }

        return new LalamoveQuotationResult(
            quotationId,
            resolvedServiceType,
            fee,
            currency,
            expiresAt,
            pickupStopId,
            dropoffStopId,
            distanceMeters);
    }

    public async Task<LalamoveOrderSnapshot> CreateOrderAsync(LalamoveOrderDispatchCommand command, CancellationToken ct)
    {
        var current = RequireSettings();
        var payload = new
        {
            data = new
            {
                quotationId = command.QuotationId,
                sender = new
                {
                    stopId = command.PickupStopId,
                    name = command.SenderName,
                    phone = NormalizeVietnamPhone(command.SenderPhone)
                },
                recipients = new[]
                {
                    new
                    {
                        stopId = command.DropoffStopId,
                        name = command.RecipientName,
                        phone = NormalizeVietnamPhone(command.RecipientPhone),
                        remarks = command.Remarks ?? string.Empty
                    }
                },
                isPODEnabled = false,
                metadata = new
                {
                    partnerOrderId = command.PartnerOrderId
                }
            }
        };

        using var document = await SendAsync(HttpMethod.Post, "/v3/orders", payload, current, ct);
        return ParseOrderSnapshot(GetDataElement(document.RootElement));
    }

    public async Task<LalamoveOrderSnapshot> GetOrderAsync(string externalOrderId, CancellationToken ct)
    {
        var current = RequireSettings();
        using var document = await SendAsync(HttpMethod.Get, $"/v3/orders/{Uri.EscapeDataString(externalOrderId)}", null, current, ct);
        return ParseOrderSnapshot(GetDataElement(document.RootElement));
    }

    public async Task<LalamoveDriverSnapshot?> GetDriverAsync(string externalOrderId, string driverId, CancellationToken ct)
    {
        var current = RequireSettings();
        using var document = await SendAsync(
            HttpMethod.Get,
            $"/v3/orders/{Uri.EscapeDataString(externalOrderId)}/drivers/{Uri.EscapeDataString(driverId)}",
            null,
            current,
            ct);
        var data = GetDataElement(document.RootElement);
        return new LalamoveDriverSnapshot(
            ReadOptionalString(data, "driverId") ?? driverId,
            ReadOptionalString(data, "name"),
            ReadOptionalString(data, "phone"),
            ReadOptionalString(data, "plateNumber"));
    }

    public async Task CancelOrderAsync(string externalOrderId, CancellationToken ct)
    {
        var current = RequireSettings();
        using var document = await SendAsync(
            HttpMethod.Delete,
            $"/v3/orders/{Uri.EscapeDataString(externalOrderId)}",
            null,
            current,
            ct);
    }

    public bool TryVerifyAndParseWebhook(string rawBody, string requestPath, out LalamoveWebhookEvent? webhookEvent)
    {
        webhookEvent = null;
        var current = settings.CurrentValue;
        if (!current.IsConfigured || string.IsNullOrWhiteSpace(rawBody))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var apiKey = ReadOptionalString(root, "apiKey");
            var signature = ReadOptionalString(root, "signature");
            var eventId = ReadOptionalString(root, "eventId");
            var eventType = ReadOptionalString(root, "eventType") ?? "ORDER_STATUS_CHANGED";
            if (!root.TryGetProperty("timestamp", out var timestampEl)
                || !TryReadInt64(timestampEl, out var timestamp)
                || !root.TryGetProperty("data", out var dataEl)
                || string.IsNullOrWhiteSpace(apiKey)
                || string.IsNullOrWhiteSpace(signature)
                || string.IsNullOrWhiteSpace(eventId))
            {
                logger.LogWarning("Lalamove webhook rejected because required metadata fields are missing.");
                return false;
            }

            if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(apiKey.Trim()),
                Encoding.UTF8.GetBytes(current.ApiKey.Trim())))
            {
                logger.LogWarning("Lalamove webhook rejected because apiKey did not match.");
                return false;
            }

            var candidatePaths = new List<string>();
            if (!string.IsNullOrWhiteSpace(requestPath))
            {
                candidatePaths.Add(requestPath.Trim());
            }

            if (!string.IsNullOrWhiteSpace(current.WebhookPath)
                && !candidatePaths.Contains(current.WebhookPath.Trim(), StringComparer.Ordinal))
            {
                candidatePaths.Add(current.WebhookPath.Trim());
            }

            var dataRaw = dataEl.GetRawText();
            var verified = false;
            foreach (var candidatePath in candidatePaths)
            {
                var rawSignature = $"{timestamp}\r\nPOST\r\n{candidatePath}\r\n\r\n{dataRaw}";
                var expectedHex = ComputeHmacSha256Hex(current.ApiSecret, rawSignature);
                if (CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(expectedHex),
                    Encoding.UTF8.GetBytes(signature.Trim().ToLowerInvariant())))
                {
                    verified = true;
                    break;
                }
            }

            if (!verified)
            {
                logger.LogWarning("Lalamove webhook signature verification failed for paths {Paths}.", string.Join(",", candidatePaths));
                return false;
            }

            var orderEl = dataEl.ValueKind == JsonValueKind.Object && dataEl.TryGetProperty("order", out var nestedOrder)
                ? nestedOrder
                : dataEl;
            var externalOrderId = ReadOptionalString(orderEl, "orderId") ?? ReadOptionalString(dataEl, "orderId") ?? string.Empty;
            var status = ReadOptionalString(orderEl, "status") ?? ReadOptionalString(dataEl, "status");
            var shareLink = ReadOptionalString(orderEl, "shareLink") ?? ReadOptionalString(dataEl, "shareLink");
            var driverId = ReadOptionalString(orderEl, "driverId") ?? ReadOptionalString(dataEl, "driverId");

            webhookEvent = new LalamoveWebhookEvent(
                eventId,
                eventType,
                timestamp,
                externalOrderId,
                status,
                shareLink,
                driverId);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private LalamoveSettings RequireSettings()
    {
        var current = settings.CurrentValue;
        if (!current.IsConfigured)
        {
            throw new OrderingException(503, "Dịch vụ giao hàng Lalamove Sandbox chưa được cấu hình API Key.");
        }

        return current;
    }

    private async Task<JsonDocument> SendAsync(
        HttpMethod method,
        string path,
        object? payload,
        LalamoveSettings current,
        CancellationToken ct)
    {
        var body = payload is null ? string.Empty : JsonSerializer.Serialize(payload);
        var timestamp = clock.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        var rawToSign = $"{timestamp}\r\n{method.Method.ToUpperInvariant()}\r\n{path}\r\n\r\n{body}";
        var signature = ComputeHmacSha256Hex(current.ApiSecret, rawToSign);

        var baseUrl = current.BaseUrl.TrimEnd('/');
        using var request = new HttpRequestMessage(method, $"{baseUrl}{path}");
        request.Headers.TryAddWithoutValidation("Authorization", $"hmac {current.ApiKey}:{timestamp}:{signature}");
        request.Headers.TryAddWithoutValidation("Market", string.IsNullOrWhiteSpace(current.Market) ? "VN" : current.Market);
        request.Headers.TryAddWithoutValidation("Request-ID", Guid.NewGuid().ToString());
        if (payload is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(current.TimeoutSeconds, 3, 60)));

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new OrderingException(504, "Kết nối tới Lalamove Sandbox bị quá thời gian chờ.");
        }
        catch (HttpRequestException error)
        {
            logger.LogWarning(error, "Lalamove request failed for {Method} {Path}.", method.Method, path);
            throw new OrderingException(503, "Không thể kết nối tới dịch vụ giao hàng Lalamove.");
        }

        using (response)
        {
            var responseText = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                var (errorId, detail) = ExtractErrorInfo(responseText);
                logger.LogWarning(
                    "Lalamove API {Method} {Path} failed with {StatusCode} ({ErrorId}): {Detail}",
                    method.Method,
                    path,
                    (int)response.StatusCode,
                    errorId ?? "none",
                    detail ?? responseText);
                var mappedStatus = response.StatusCode switch
                {
                    HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => 400,
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => 502,
                    HttpStatusCode.NotFound => 404,
                    HttpStatusCode.Conflict => 409,
                    _ => 502
                };
                throw new OrderingException(
                    mappedStatus,
                    FormatErrorMessage(errorId, detail, response.StatusCode));
            }

            if (string.IsNullOrWhiteSpace(responseText))
            {
                return JsonDocument.Parse("{}");
            }

            return JsonDocument.Parse(responseText);
        }
    }

    public static string NormalizeVietnamPhone(string phone)
    {
        var trimmed = (phone ?? string.Empty).Trim().Replace(" ", "").Replace("-", "");
        if (trimmed.StartsWith('+'))
        {
            return trimmed;
        }

        if (trimmed.StartsWith("84", StringComparison.Ordinal) && trimmed.Length >= 10)
        {
            return "+" + trimmed;
        }

        if (trimmed.StartsWith('0') && trimmed.Length >= 9)
        {
            return "+84" + trimmed[1..];
        }

        return "+84" + trimmed;
    }

    private static string ComputeHmacSha256Hex(string secret, string data)
    {
        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var dataBytes = Encoding.UTF8.GetBytes(data);
        var hash = HMACSHA256.HashData(keyBytes, dataBytes);
        return Convert.ToHexStringLower(hash);
    }

    private static LalamoveOrderSnapshot ParseOrderSnapshot(JsonElement data)
    {
        var externalOrderId = ReadRequiredString(data, "orderId");
        var status = ReadOptionalString(data, "status") ?? "ASSIGNING_DRIVER";
        var shareLink = ReadOptionalString(data, "shareLink");
        var driverId = ReadOptionalString(data, "driverId");
        decimal? fee = null;
        string? currency = null;
        if (data.TryGetProperty("priceBreakdown", out var price) && price.ValueKind == JsonValueKind.Object)
        {
            fee = ReadDecimal(price, "total");
            currency = ReadOptionalString(price, "currency");
        }

        return new LalamoveOrderSnapshot(
            externalOrderId,
            status,
            fee,
            currency,
            shareLink,
            driverId,
            null,
            null,
            null);
    }

    private static JsonElement GetDataElement(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data))
        {
            return data;
        }

        return root;
    }

    private static (string? ErrorId, string? Detail) ExtractErrorInfo(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return (null, null);
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
            {
                foreach (var err in errors.EnumerateArray())
                {
                    var errorId = ReadOptionalString(err, "id");
                    var msg = ReadOptionalString(err, "message") ?? ReadOptionalString(err, "detail");
                    if (!string.IsNullOrWhiteSpace(msg) || !string.IsNullOrWhiteSpace(errorId))
                    {
                        return (errorId, msg);
                    }
                }
            }

            return (ReadOptionalString(root, "id"), ReadOptionalString(root, "message"));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    public static string FormatErrorMessage(string? errorId, string? detail, HttpStatusCode statusCode)
    {
        var combined = $"{errorId} {detail}".Trim();
        if (combined.Contains("out of service area", StringComparison.OrdinalIgnoreCase)
            || string.Equals(errorId, "ERR_OUT_OF_SERVICE_AREA", StringComparison.OrdinalIgnoreCase))
        {
            return "Địa chỉ giao hàng nằm ngoài phạm vi phục vụ của Lalamove hoặc quá xa khu vực nhà hàng.";
        }

        if (combined.Contains("quotation", StringComparison.OrdinalIgnoreCase)
            && combined.Contains("expired", StringComparison.OrdinalIgnoreCase)
            || string.Equals(errorId, "ERR_INVALID_QUOTATION_ID", StringComparison.OrdinalIgnoreCase))
        {
            return "Báo giá giao hàng Lalamove đã hết hạn. Vui lòng tính lại phí giao hàng.";
        }

        if (combined.Contains("phone", StringComparison.OrdinalIgnoreCase)
            || string.Equals(errorId, "ERR_INVALID_PHONE_NUMBER", StringComparison.OrdinalIgnoreCase))
        {
            return "Số điện thoại người nhận hoặc hotline nhà hàng không đúng định dạng hỗ trợ của Lalamove.";
        }

        if (combined.Contains("insufficient", StringComparison.OrdinalIgnoreCase)
            || string.Equals(errorId, "ERR_INSUFFICIENT_CREDIT", StringComparison.OrdinalIgnoreCase))
        {
            return "Tài khoản Lalamove hiện không đủ số dư để điều phối tài xế.";
        }

        if (combined.Contains("cancel", StringComparison.OrdinalIgnoreCase)
            || string.Equals(errorId, "ERR_CANCELLATION_FORBIDDEN", StringComparison.OrdinalIgnoreCase))
        {
            return "Không thể hủy cuốc giao hàng Lalamove ở trạng thái hiện tại.";
        }

        if (combined.Contains("latitude", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("longitude", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("coordinate", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("address", StringComparison.OrdinalIgnoreCase))
        {
            return "Địa chỉ hoặc tọa độ giao hàng không hợp lệ cho Lalamove. Vui lòng chọn lại địa chỉ cụ thể hơn.";
        }

        if (statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return "Xác thực dịch vụ giao hàng Lalamove không thành công.";
        }

        if (statusCode == HttpStatusCode.NotFound)
        {
            return "Không tìm thấy đơn giao hàng tương ứng trên Lalamove.";
        }

        return "Không thể xử lý yêu cầu giao hàng Lalamove. Vui lòng kiểm tra lại địa chỉ hoặc thử lại sau.";
    }

    private static string ReadRequiredString(JsonElement element, string property)
    {
        return ReadOptionalString(element, property)
            ?? throw new OrderingException(502, $"Phản hồi từ Lalamove thiếu trường '{property}'.");
    }

    private static string? ReadOptionalString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    private static decimal? ReadDecimal(JsonElement element, string property)
    {
        var raw = ReadOptionalString(element, property);
        return decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static DateTimeOffset? ReadOptionalDateTimeOffset(JsonElement element, string property)
    {
        var raw = ReadOptionalString(element, property);
        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;
    }

    private static bool TryReadInt64(JsonElement element, out long value)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out value))
        {
            return true;
        }

        if (element.ValueKind == JsonValueKind.String
            && long.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        value = 0;
        return false;
    }
}
