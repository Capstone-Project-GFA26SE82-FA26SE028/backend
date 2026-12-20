using ApiGateway.DTOs.Customer;
using ApiGateway.Realtime;
using Backend.Contracts.Customer;
using Google.Protobuf.WellKnownTypes;
using Microsoft.AspNetCore.Mvc;

namespace ApiGateway.Controllers.Customer;

[ApiController]
[Route("api/feedbacks")]
public sealed class FeedbackController(
    Backend.Contracts.Customer.FeedbackGrpc.FeedbackGrpcClient client,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null,
    ITableSessionRealtimePublisher? sessionRealtimePublisher = null,
    IRestaurantStaffScopeResolver? scopeResolver = null) : CustomerControllerBase
{
    [HttpPost]
    public Task<IActionResult> Submit([FromBody] SubmitFeedbackRequestDTO request, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var rpcRequest = new SubmitFeedbackRequest
            {
                OrderRef = request.OrderRef.ToString(),
                AccessToken = request.AccessToken ?? string.Empty,
                Star = request.Star
            };

            if (request.CustomerId.HasValue)
            {
                rpcRequest.CustomerId = request.CustomerId.Value.ToString();
            }

            if (request.Comment is not null)
            {
                rpcRequest.Comment = request.Comment;
            }

            if (request.Items is not null)
            {
                foreach (var item in request.Items)
                {
                    var mappedItem = new FeedbackItemInfo
                    {
                        OrderItemRef = item.OrderItemRef.ToString(),
                        Star = item.Star
                    };

                    if (item.Comment is not null)
                    {
                        mappedItem.Comment = item.Comment;
                    }

                    rpcRequest.Items.Add(mappedItem);
                }
            }

            var reply = await client.SubmitAsync(rpcRequest, Options(ct));
            await PublishFeedbackSubmittedAsync(request.OrderRef, ct);
            return MapFeedback(reply);
        }, ct, 201);
    }

    [HttpPost("access")]
    public Task<IActionResult> CreateAccess([FromBody] CreateFeedbackAccessDTO request, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.CreateAccessAsync(new FeedbackAccessRequest
            {
                OrderRef = request.OrderRef.ToString()
            }, Options(ct));

            return new { AccessToken = reply.AccessToken };
        }, ct);
    }

    [HttpGet("orders/{orderRef:guid}")]
    public Task<IActionResult> GetByOrder(Guid orderRef, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.GetByOrderAsync(new FeedbackOrderRequest
            {
                OrderRef = orderRef.ToString()
            }, Options(ct));

            return MapFeedback(reply);
        }, ct);
    }

    [HttpGet]
    public Task<IActionResult> GetAll([FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] int? star = null, CancellationToken ct = default)
    {
        return Execute(async () =>
        {
            var rpcRequest = new FeedbackListRequest
            {
                Page = page,
                PageSize = pageSize
            };

            if (star.HasValue)
            {
                rpcRequest.Star = star.Value;
            }

            var reply = await client.GetAllAsync(rpcRequest, Options(ct));
            return new
            {
                Items = reply.Items.Select(MapFeedback).ToList(),
                TotalCount = reply.TotalCount,
                Page = page,
                PageSize = pageSize
            };
        }, ct);
    }

    [HttpGet("summary")]
    public Task<IActionResult> GetSummary(CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.GetSummaryAsync(new Empty(), Options(ct));
            return new
            {
                AverageRating = reply.AverageRating,
                TotalFeedbacks = reply.TotalFeedbacks,
                StarDistribution = new
                {
                    Star5 = reply.Star5Count,
                    Star4 = reply.Star4Count,
                    Star3 = reply.Star3Count,
                    Star2 = reply.Star2Count,
                    Star1 = reply.Star1Count
                }
            };
        }, ct);
    }

    private async Task PublishFeedbackSubmittedAsync(Guid orderRef, CancellationToken ct)
    {
        if (sessionRealtimePublisher is not null
            && Guid.TryParse(Request.Headers["x-table-session-id"].ToString(), out var tableSessionId)
            && tableSessionId != Guid.Empty)
        {
            await sessionRealtimePublisher.PublishBillingUpdatedAsync(new TableSessionBillingRealtimeEvent
            {
                TableSessionId = tableSessionId,
                Action = "feedback_submitted"
            }, ct);
        }

        if (staffRealtimePublisher is null)
        {
            return;
        }

        Guid? restaurantId = null;
        if (scopeResolver is not null)
        {
            restaurantId = await scopeResolver.ResolveRestaurantIdAsync(HttpContext, ct);
        }
        else if (Guid.TryParse(Request.Headers["x-restaurant-id"].ToString(), out var headerId) && headerId != Guid.Empty)
        {
            restaurantId = headerId;
        }

        if (restaurantId.HasValue && restaurantId.Value != Guid.Empty)
        {
            await staffRealtimePublisher.PublishWaiterUpdatedAsync(new RestaurantStaffRealtimeEvent
            {
                RestaurantId = restaurantId.Value,
                Scope = "feedback",
                Action = "feedback_submitted",
                OrderId = orderRef
            }, ct);
        }
    }

    private static object MapFeedback(FeedbackInfo info)
    {
        return new
        {
            FeedbackId = info.FeedbackId,
            OrderRef = info.OrderRef,
            CustomerId = info.HasCustomerId && !string.IsNullOrEmpty(info.CustomerId) ? info.CustomerId : null,
            CustomerName = info.HasCustomerName ? info.CustomerName : null,
            Star = info.Star,
            Comment = info.HasComment ? info.Comment : null,
            SubmittedAt = info.SubmittedAt,
            Items = info.Items.Select(i => new
            {
                OrderItemRef = i.OrderItemRef,
                Star = i.Star,
                Comment = i.HasComment ? i.Comment : null
            }).ToList()
        };
    }
}

