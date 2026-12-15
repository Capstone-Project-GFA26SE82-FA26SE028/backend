using System.Globalization;
using System.Text.Json;
using ApiGateway.Settings;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace ApiGateway.Services;

public sealed record AddressSuggestionDto(
    string DisplayName,
    string? Latitude,
    string? Longitude,
    string? PlaceId,
    bool IsApproximate = false);

public interface IGeocodingService
{
    Task<IReadOnlyList<AddressSuggestionDto>> SearchAsync(string query, double? biasLat, double? biasLng, CancellationToken ct);
    Task<AddressSuggestionDto?> GetPlaceDetailAsync(string placeId, CancellationToken ct);
    Task<AddressSuggestionDto?> GeocodeAsync(string address, double? biasLat, double? biasLng, CancellationToken ct);
    Task<string?> ReverseGeocodeAsync(double latitude, double longitude, CancellationToken ct);
}

public sealed class GeocodingService(
    HttpClient http,
    IOptionsMonitor<VietMapSettings> vietMapSettings,
    IMemoryCache cache,
    ILogger<GeocodingService> logger) : IGeocodingService
{
    private static readonly TimeSpan SearchCacheTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PlaceDetailCacheTtl = TimeSpan.FromMinutes(30);

    public async Task<IReadOnlyList<AddressSuggestionDto>> SearchAsync(
        string query, double? biasLat, double? biasLng, CancellationToken ct)
    {
        var trimmed = (query ?? string.Empty).Trim();
        if (trimmed.Length < 3)
        {
            return [];
        }

        var vm = vietMapSettings.CurrentValue;
        if (!vm.IsConfigured)
        {
            logger.LogWarning("VietMap:ApiKey is not configured; address autocomplete skipped.");
            return [];
        }

        var (lat, lng) = NormalizeBias(biasLat, biasLng);
        var cacheKey = $"vm:search:{lat?.ToString("0.##", CultureInfo.InvariantCulture)}:{lng?.ToString("0.##", CultureInfo.InvariantCulture)}:{trimmed.ToLowerInvariant()}";
        if (cache.TryGetValue(cacheKey, out IReadOnlyList<AddressSuggestionDto>? cached) && cached is not null)
        {
            return cached;
        }

        var results = await TryVietMapAutocompleteAsync(trimmed, lat, lng, 5, vm, ct);
        if (results.Count > 0)
        {
            cache.Set(cacheKey, results, SearchCacheTtl);
        }

        return results;
    }

    public async Task<AddressSuggestionDto?> GetPlaceDetailAsync(string placeId, CancellationToken ct)
    {
        var trimmed = (placeId ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        var vm = vietMapSettings.CurrentValue;
        if (!vm.IsConfigured)
        {
            return null;
        }

        var cacheKey = $"vm:place:{trimmed}";
        if (cache.TryGetValue(cacheKey, out AddressSuggestionDto? cached) && cached is not null)
        {
            return cached;
        }

        var dto = await TryVietMapPlaceDetailAsync(trimmed, vm, ct);
        if (dto is not null)
        {
            cache.Set(cacheKey, dto, PlaceDetailCacheTtl);
        }

        return dto;
    }

    public async Task<AddressSuggestionDto?> GeocodeAsync(
        string address, double? biasLat, double? biasLng, CancellationToken ct)
    {
        var trimmed = (address ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        var vm = vietMapSettings.CurrentValue;
        if (!vm.IsConfigured)
        {
            logger.LogWarning("VietMap:ApiKey is not configured; geocode skipped.");
            return null;
        }

        var (lat, lng) = NormalizeBias(biasLat, biasLng);
        var cacheKey = $"vm:geocode:{lat?.ToString("0.##", CultureInfo.InvariantCulture)}:{lng?.ToString("0.##", CultureInfo.InvariantCulture)}:{trimmed.ToLowerInvariant()}";
        if (cache.TryGetValue(cacheKey, out AddressSuggestionDto? cached) && cached is not null)
        {
            return cached;
        }

        var resolved = await TryVietMapGeocodeAsync(trimmed, lat, lng, vm, ct);
        if (resolved is not null)
        {
            cache.Set(cacheKey, resolved, SearchCacheTtl);
        }

        return resolved;
    }

    public async Task<string?> ReverseGeocodeAsync(double latitude, double longitude, CancellationToken ct)
    {
        if (latitude is < -90 or > 90 || longitude is < -180 or > 180)
        {
            return null;
        }

        var vm = vietMapSettings.CurrentValue;
        if (!vm.IsConfigured)
        {
            logger.LogWarning("VietMap:ApiKey is not configured; reverse geocode skipped.");
            return null;
        }

        var latRounded = Math.Round(latitude, 5);
        var lngRounded = Math.Round(longitude, 5);
        var cacheKey = $"vm:reverse:{latRounded.ToString(CultureInfo.InvariantCulture)}:{lngRounded.ToString(CultureInfo.InvariantCulture)}";
        if (cache.TryGetValue(cacheKey, out string? cached) && !string.IsNullOrWhiteSpace(cached))
        {
            return cached;
        }

        var address = await TryVietMapReverseAsync(latitude, longitude, vm, ct);
        if (!string.IsNullOrWhiteSpace(address))
        {
            cache.Set(cacheKey, address, SearchCacheTtl);
        }

        return address;
    }

    private async Task<IReadOnlyList<AddressSuggestionDto>> TryVietMapAutocompleteAsync(
        string input, double? biasLat, double? biasLng, int limit, VietMapSettings vm, CancellationToken ct)
    {
        var focus = biasLat.HasValue && biasLng.HasValue
            ? $"&focus={FormatCoord(biasLat.Value)},{FormatCoord(biasLng.Value)}"
            : string.Empty;
        var url = $"{vm.BaseUrl.TrimEnd('/')}/autocomplete/v4?apikey={Uri.EscapeDataString(vm.ApiKey.Trim())}&text={Uri.EscapeDataString(input)}{focus}";
        using var doc = await SendJsonAsync(url, vm.TimeoutSeconds, ct);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<AddressSuggestionDto>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var refId = ReadString(item, "ref_id");
            var display = FormatVietMapDisplay(item);
            if (string.IsNullOrWhiteSpace(refId) || string.IsNullOrWhiteSpace(display))
            {
                continue;
            }

            list.Add(new AddressSuggestionDto(display, null, null, refId.Trim()));
            if (list.Count >= limit)
            {
                break;
            }
        }

        return list;
    }

    private async Task<AddressSuggestionDto?> TryVietMapPlaceDetailAsync(
        string refId, VietMapSettings vm, CancellationToken ct)
    {
        var url = $"{vm.BaseUrl.TrimEnd('/')}/place/v4?apikey={Uri.EscapeDataString(vm.ApiKey.Trim())}&refid={Uri.EscapeDataString(refId)}";
        using var doc = await SendJsonAsync(url, vm.TimeoutSeconds, ct);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!TryReadDouble(doc.RootElement, "lat", out var lat) || !TryReadDouble(doc.RootElement, "lng", out var lng))
        {
            return null;
        }

        var display = FormatVietMapDisplay(doc.RootElement) ?? refId;
        return new AddressSuggestionDto(display, FormatCoord(lat), FormatCoord(lng), refId);
    }

    private async Task<AddressSuggestionDto?> TryVietMapGeocodeAsync(
        string address, double? biasLat, double? biasLng, VietMapSettings vm, CancellationToken ct)
    {
        var focus = biasLat.HasValue && biasLng.HasValue
            ? $"&focus={FormatCoord(biasLat.Value)},{FormatCoord(biasLng.Value)}"
            : string.Empty;
        var url = $"{vm.BaseUrl.TrimEnd('/')}/search/v4?apikey={Uri.EscapeDataString(vm.ApiKey.Trim())}&text={Uri.EscapeDataString(address)}{focus}";
        using var doc = await SendJsonAsync(url, vm.TimeoutSeconds, ct);
        if (doc is not null && doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var display = FormatVietMapDisplay(item) ?? address;
                var refId = ReadString(item, "ref_id")?.Trim();
                if (TryReadDouble(item, "lat", out var lat) && TryReadDouble(item, "lng", out var lng))
                {
                    return new AddressSuggestionDto(display, FormatCoord(lat), FormatCoord(lng), refId);
                }

                if (!string.IsNullOrWhiteSpace(refId))
                {
                    var detail = await GetPlaceDetailAsync(refId, ct);
                    if (detail is not null)
                    {
                        return detail;
                    }
                }
            }
        }

        var predictions = await TryVietMapAutocompleteAsync(address, biasLat, biasLng, 1, vm, ct);
        var firstPlaceId = predictions.FirstOrDefault()?.PlaceId;
        return !string.IsNullOrWhiteSpace(firstPlaceId)
            ? await GetPlaceDetailAsync(firstPlaceId, ct)
            : null;
    }

    private async Task<string?> TryVietMapReverseAsync(
        double latitude, double longitude, VietMapSettings vm, CancellationToken ct)
    {
        var url = $"{vm.BaseUrl.TrimEnd('/')}/reverse/v4?apikey={Uri.EscapeDataString(vm.ApiKey.Trim())}&lat={FormatCoord(latitude)}&lng={FormatCoord(longitude)}";
        using var doc = await SendJsonAsync(url, vm.TimeoutSeconds, ct);
        if (doc is null)
        {
            return null;
        }

        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            return FormatVietMapDisplay(doc.RootElement);
        }

        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var display = FormatVietMapDisplay(item);
                if (!string.IsNullOrWhiteSpace(display))
                {
                    return display;
                }
            }
        }

        return null;
    }

    private static string? FormatVietMapDisplay(JsonElement element)
    {
        var display = ReadString(element, "display");
        if (!string.IsNullOrWhiteSpace(display))
        {
            return display.Trim();
        }

        var name = ReadString(element, "name")?.Trim();
        var address = ReadString(element, "address")?.Trim();
        if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(address))
        {
            return address.StartsWith(name, StringComparison.OrdinalIgnoreCase)
                ? address
                : $"{name}, {address}";
        }

        return !string.IsNullOrWhiteSpace(address) ? address : name;
    }

    private async Task<JsonDocument?> SendJsonAsync(string url, int timeoutSeconds, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 2, 20)));
            using var response = await http.SendAsync(request, timeoutCts.Token);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("VietMap upstream returned {StatusCode}.", (int)response.StatusCode);
                return null;
            }

            var text = await response.Content.ReadAsStringAsync(timeoutCts.Token);
            return string.IsNullOrWhiteSpace(text) ? null : JsonDocument.Parse(text);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "VietMap upstream request failed.");
            }

            return null;
        }
    }

    private static (double? Lat, double? Lng) NormalizeBias(double? lat, double? lng)
    {
        if (lat is >= -90 and <= 90 && lng is >= -180 and <= 180)
        {
            return (lat, lng);
        }

        return (null, null);
    }

    private static bool TryReadDouble(JsonElement element, string property, out double value)
    {
        value = 0;
        if (!element.TryGetProperty(property, out var prop))
        {
            return false;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.Number => prop.TryGetDouble(out value),
            JsonValueKind.String => double.TryParse(prop.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value),
            _ => false
        };
    }

    private static string? ReadString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static string FormatCoord(double value)
    {
        return value.ToString("0.000000", CultureInfo.InvariantCulture);
    }
}
