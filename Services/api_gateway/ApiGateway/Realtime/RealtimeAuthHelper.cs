using Backend.Contracts.Identity;
using Grpc.Core;
using Microsoft.AspNetCore.SignalR;

namespace ApiGateway.Realtime;

internal static class RealtimeAuthHelper
{
    public static string? ResolveBearerToken(HttpContext? httpContext)
    {
        if (httpContext is null)
        {
            return null;
        }

        var authorization = httpContext.Request.Headers.Authorization.ToString();
        if (!string.IsNullOrWhiteSpace(authorization))
        {
            const string prefix = "Bearer ";
            return authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? authorization[prefix.Length..].Trim()
                : authorization.Trim();
        }

        var queryToken = httpContext.Request.Query["access_token"].ToString();
        return string.IsNullOrWhiteSpace(queryToken) ? null : queryToken.Trim();
    }

    public static async Task<UserInfo?> GetActiveUserAsync(
        UserGrpc.UserGrpcClient usersClient,
        HttpContext? httpContext,
        ILogger logger,
        CancellationToken ct)
    {
        var token = ResolveBearerToken(httpContext);
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        try
        {
            var headers = new Metadata
            {
                { "authorization", $"Bearer {token}" }
            };
            var ip = httpContext?.Connection.RemoteIpAddress?.ToString();
            if (!string.IsNullOrWhiteSpace(ip))
            {
                headers.Add("x-client-ip", ip);
            }

            var reply = await usersClient.GetMeAsync(
                new GetMeRequest(),
                headers,
                deadline: DateTime.UtcNow.AddSeconds(5),
                cancellationToken: ct);

            if (!reply.IsSuccess || reply.Result is null || !reply.Result.IsActive)
            {
                return null;
            }

            return reply.Result;
        }
        catch (RpcException ex)
        {
            logger.LogDebug(ex, "Rejected realtime connection due to identity error.");
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public static Task<UserInfo?> GetActiveUserAsync(
        UserGrpc.UserGrpcClient usersClient,
        HubCallerContext context,
        ILogger logger)
    {
        return GetActiveUserAsync(usersClient, context.GetHttpContext(), logger, context.ConnectionAborted);
    }
}
