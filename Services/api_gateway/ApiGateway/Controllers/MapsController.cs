using ApiGateway.Services;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers;

[ApiController]
[Route("api/maps")]
public sealed class MapsController(IGeocodingService geocoding) : ControllerBase
{
    [HttpGet("autocomplete")]
    public async Task<IActionResult> Autocomplete(
        [FromQuery] string? q,
        [FromQuery] double? lat,
        [FromQuery] double? lng,
        CancellationToken ct)
    {
        var query = q?.Trim() ?? string.Empty;
        if (query.Length > 300)
        {
            return BadRequest(new ResponseDTO("Từ khóa tìm kiếm địa chỉ tối đa 300 ký tự.", 400));
        }

        if (query.Length < 3)
        {
            return Ok(new ResponseDTO("OK", 200, true, Array.Empty<AddressSuggestionDto>()));
        }

        var items = await geocoding.SearchAsync(query, lat, lng, ct);
        return Ok(new ResponseDTO("OK", 200, true, items));
    }

    [HttpGet("place")]
    public async Task<IActionResult> Place([FromQuery] string? placeId, CancellationToken ct)
    {
        var id = placeId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(id) || id.Length > 500)
        {
            return BadRequest(new ResponseDTO("Mã địa điểm không hợp lệ.", 400));
        }

        var detail = await geocoding.GetPlaceDetailAsync(id, ct);
        if (detail is null)
        {
            return NotFound(new ResponseDTO("Không tìm thấy tọa độ cho địa điểm đã chọn.", 404));
        }

        return Ok(new ResponseDTO("OK", 200, true, detail));
    }

    [HttpGet("geocode")]
    public async Task<IActionResult> Geocode(
        [FromQuery] string? address,
        [FromQuery] double? lat,
        [FromQuery] double? lng,
        CancellationToken ct)
    {
        var query = address?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(query) || query.Length > 500)
        {
            return BadRequest(new ResponseDTO("Vui lòng nhập địa chỉ hợp lệ (tối đa 500 ký tự).", 400));
        }

        var found = await geocoding.GeocodeAsync(query, lat, lng, ct);
        return Ok(new ResponseDTO("OK", 200, true, found));
    }

    [HttpGet("reverse")]
    public async Task<IActionResult> Reverse(
        [FromQuery] double lat,
        [FromQuery] double lng,
        CancellationToken ct)
    {
        if (lat is < -90 or > 90 || lng is < -180 or > 180)
        {
            return BadRequest(new ResponseDTO("Tọa độ vĩ độ/kinh độ không hợp lệ.", 400));
        }

        var address = await geocoding.ReverseGeocodeAsync(lat, lng, ct);
        return Ok(new ResponseDTO("OK", 200, true, new { address }));
    }
}
