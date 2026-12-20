using System.Globalization;
using ApiGateway.DTOs.Restaurant;
using ApiGateway.Realtime;
using Backend.Contracts.Restaurant;
using Microsoft.AspNetCore.Mvc;
using Grpc.Core;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.RestaurantManagement;

[ApiController]
[Route("api/table-sessions/{sessionId:guid}/guest-access")]
public sealed class GuestAccessController(
    GuestAccessGrpc.GuestAccessGrpcClient client,
    ITableSessionRealtimePublisher? sessionRealtimePublisher = null,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null,
    RestaurantAccessGrpc.RestaurantAccessGrpcClient? restaurantAccessClient = null) : ManagementControllerBase
{
    [HttpPost("join")]
    public Task<IActionResult> Join(Guid sessionId, JoinTableSessionDto body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            GuestAccessReply reply;
            try
            {
                reply = await client.JoinAsync(new GuestJoinRequest
                {
                    TableSessionId = sessionId.ToString(),
                    PhoneOrCode = body.PhoneOrCode?.Trim() ?? string.Empty
                }, Options(ct));
            }
            catch (RpcException error) when (!ct.IsCancellationRequested
                && error.Trailers.GetValue("management-error-code") is string code && code.StartsWith("Loyalty", StringComparison.Ordinal))
            {
                var status = error.StatusCode switch
                {
                    Grpc.Core.StatusCode.InvalidArgument => 400,
                    Grpc.Core.StatusCode.PermissionDenied => 403,
                    Grpc.Core.StatusCode.NotFound => 404,
                    Grpc.Core.StatusCode.AlreadyExists or Grpc.Core.StatusCode.FailedPrecondition => 409,
                    _ => 503
                };
                return StatusCode(status, new ResponseDTO(error.Status.Detail, status, result: new
                {
                    TableSessionId = sessionId,
                    LoyaltyLinkStatus = status == 409 ? "Conflict" : "Failed",
                    Code = code,
                    Retryable = status == 503
                }));
            }

            var result = Map(reply);
            var isHttps = Request.IsHttps;
            Response.Cookies.Append(CookieName(sessionId), reply.Token, new CookieOptions
            {
                HttpOnly = true,
                Secure = isHttps,
                SameSite = isHttps ? SameSiteMode.None : SameSiteMode.Lax,
                Path = "/api",
                Expires = new DateTimeOffset(result.ExpiresAt)
            });

            if (result.CustomerId.HasValue)
            {
                if (sessionRealtimePublisher is not null)
                {
                    await sessionRealtimePublisher.PublishBillingUpdatedAsync(new TableSessionBillingRealtimeEvent
                    {
                        TableSessionId = sessionId,
                        Action = "guest_loyalty_linked"
                    }, ct);
                }

                if (staffRealtimePublisher is not null && restaurantAccessClient is not null)
                {
                    try
                    {
                        var scope = await restaurantAccessClient.ResolveDataScopeAsync(
                            new RestaurantDataScopeRequest
                            {
                                TableSessionId = sessionId.ToString(),
                                GuestToken = reply.Token,
                                AllowCustomer = true
                            },
                            deadline: DateTime.UtcNow.AddSeconds(5),
                            cancellationToken: ct);
                        if (Guid.TryParse(scope.RestaurantId, out var restaurantId) && restaurantId != Guid.Empty)
                        {
                            await staffRealtimePublisher.PublishWaiterUpdatedAsync(new RestaurantStaffRealtimeEvent
                            {
                                RestaurantId = restaurantId,
                                Scope = "tables",
                                Action = "guest_loyalty_linked",
                                TableSessionId = sessionId
                            }, ct);
                        }
                    }
                    catch (RpcException) when (!ct.IsCancellationRequested)
                    {
                    }
                }
            }

            return result;
        }, ct);
    }

    [HttpGet("me")]
    public Task<IActionResult> GetMe(Guid sessionId, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.GetMeAsync(new GuestAccessRequest
            {
                TableSessionId = sessionId.ToString(),
                Token = Request.Cookies[CookieName(sessionId)] ?? ""
            }, Options(ct));
            return Map(reply);
        }, ct);
    }

    private static string CookieName(Guid sessionId)
    {
        return $"guest_access_{sessionId:N}";
    }

    private static GuestAccessDto Map(GuestAccessReply reply)
    {
        return new GuestAccessDto
        {
            TableSessionId = Guid.Parse(reply.TableSessionId),
            ExpiresAt = DateTime.Parse(reply.ExpiresAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            CustomerId = reply.HasCustomerId && Guid.TryParse(reply.CustomerId, out var customerId) ? customerId : null,
            CustomerName = reply.HasCustomerName ? reply.CustomerName : null,
            AvailablePoints = reply.HasAvailablePoints ? reply.AvailablePoints : null,
            LoyaltyTierName = reply.HasLoyaltyTierName ? reply.LoyaltyTierName : null,
            LoyaltyLinkStatus = string.IsNullOrEmpty(reply.LoyaltyLinkStatus)
                ? reply.HasCustomerId ? "Linked" : "NotRequested" : reply.LoyaltyLinkStatus
        };
    }
}
