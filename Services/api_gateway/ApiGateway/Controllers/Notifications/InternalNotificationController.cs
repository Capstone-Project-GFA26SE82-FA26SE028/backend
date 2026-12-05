using System.Security.Cryptography;
using System.Text;
using ApiGateway.Realtime;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.Notifications;

[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("api/internal/notifications")]
public sealed class InternalNotificationController(
    INotificationRealtimePublisher publisher,
    IConfiguration configuration) : ControllerBase
{
    [HttpPost("dispatch")]
    public async Task<IActionResult> Dispatch([FromBody] NotificationDispatchRequest payload, CancellationToken ct)
    {
        if (!HasValidServiceKey(configuration, Request))
        {
            return StatusCode(403, new ResponseDTO("Không có quyền phát thông báo nội bộ.", 403));
        }

        await publisher.DispatchAsync(payload, ct);
        return Ok(new ResponseDTO("Thành công.", 200, true, null));
    }

    internal static bool HasValidServiceKey(IConfiguration configuration, HttpRequest request)
    {
        var expected = configuration["Notifications:ServiceKey"];
        var supplied = request.Headers["x-notification-key"].ToString();
        return !string.IsNullOrEmpty(expected) && expected.Length >= 32 && !string.IsNullOrEmpty(supplied)
            && CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expected),
                Encoding.UTF8.GetBytes(supplied));
    }
}
