using Backend.Contracts.Restaurant;
using Grpc.Core;
using Microsoft.AspNetCore.SignalR;

namespace ApiGateway.Realtime;

public sealed class TableSessionHub(GuestAccessGrpc.GuestAccessGrpcClient guestAccessClient) : Hub
{
    public static string GroupName(Guid sessionId)
    {
        return $"table-session:{sessionId:N}";
    }

    public async Task JoinTableSession(Guid sessionId)
    {
        if (sessionId == Guid.Empty)
        {
            throw new HubException("Phiên bàn không hợp lệ.");
        }

        var httpContext = Context.GetHttpContext();
        var token = httpContext?.Request.Cookies[$"guest_access_{sessionId:N}"] ?? string.Empty;
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new HubException("Thiếu quyền truy cập phiên bàn.");
        }

        try
        {
            await guestAccessClient.GetMeAsync(
                new GuestAccessRequest
                {
                    TableSessionId = sessionId.ToString(),
                    Token = token
                },
                deadline: DateTime.UtcNow.AddSeconds(5),
                cancellationToken: Context.ConnectionAborted);
        }
        catch (RpcException ex)
        {
            throw new HubException(ex.Status.Detail);
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(sessionId), Context.ConnectionAborted);
    }

    public Task LeaveTableSession(Guid sessionId)
    {
        if (sessionId == Guid.Empty)
        {
            return Task.CompletedTask;
        }

        return Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(sessionId), Context.ConnectionAborted);
    }
}
