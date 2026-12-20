using ApiGateway.Realtime;
using ApiGateway.Swagger;
using Backend.Contracts.Identity;
using Backend.Contracts.Notifications;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.Notifications;

namespace ApiGateway.Controllers.Notifications;

[ApiController]
[RequireBearerToken]
[Route("api/notifications")]
public sealed class NotificationController(
    NotificationGrpc.NotificationGrpcClient client,
    INotificationRealtimePublisher? notificationRealtimePublisher = null,
    UserGrpc.UserGrpcClient? usersClient = null,
    ILogger<NotificationController>? logger = null) : NotificationControllerBase
{
    [HttpGet]
    public Task<IActionResult> GetAll([FromQuery] NotificationQuery query, CancellationToken ct)
    {
        return Execute(async () => Reply(await client.GetAllAsync(RequestFor(body: query), Options(ct))), ct);
    }

    [HttpGet("unread-count")]
    public Task<IActionResult> UnreadCount(CancellationToken ct)
    {
        return Execute(async () => Reply(await client.UnreadCountAsync(RequestFor(), Options(ct))), ct);
    }

    [HttpGet("{id:guid}")]
    public Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        return Execute(async () => Reply(await client.GetByIdAsync(RequestFor(id: id), Options(ct))), ct);
    }

    [HttpPatch("{id:guid}/read")]
    public Task<IActionResult> MarkRead(Guid id, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.MarkReadAsync(RequestFor(id: id), Options(ct));
            if (reply.StatusCode is >= 200 and < 300)
            {
                await PublishNotificationsUpdatedAsync("read", id, ct);
            }

            return Reply(reply);
        }, ct);
    }

    [HttpPatch("read-all")]
    public Task<IActionResult> MarkAllRead(CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.MarkReadAsync(RequestFor(), Options(ct));
            if (reply.StatusCode is >= 200 and < 300)
            {
                await PublishNotificationsUpdatedAsync("read_all", null, ct);
            }

            return Reply(reply);
        }, ct);
    }

    private async Task PublishNotificationsUpdatedAsync(string action, Guid? notificationId, CancellationToken ct)
    {
        if (notificationRealtimePublisher is null || usersClient is null || logger is null)
        {
            return;
        }

        var user = await RealtimeAuthHelper.GetActiveUserAsync(usersClient, HttpContext, logger, ct);
        if (user is null || !Guid.TryParse(user.UserId, out var userId) || userId == Guid.Empty)
        {
            return;
        }

        await notificationRealtimePublisher.PublishUserEventAsync(
            userId,
            "NotificationsUpdated",
            new
            {
                Action = action,
                NotificationId = notificationId
            },
            ct);
    }
}
