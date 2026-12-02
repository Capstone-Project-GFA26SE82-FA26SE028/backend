using System.Globalization;
using Backend.Contracts.Customer;
using Customer.BLL.Interfaces;
using Customer.Common.DTOs;
using Customer.Common.Exceptions;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Customer.DAL.Models;
using Microsoft.EntityFrameworkCore;
using Shared.Persistence.RestaurantIsolation;
using System.Security.Cryptography;
using System.Text;

namespace Customer.API.GrpcServices;

public sealed class FeedbackGrpcService(IFeedbackService service, CustomerDbContext db, RestaurantDataScope scope,
    TimeProvider clock) : Backend.Contracts.Customer.FeedbackGrpc.FeedbackGrpcBase
{
    public override async Task<FeedbackAccessReply> CreateAccess(FeedbackAccessRequest request, ServerCallContext context)
    {
        try
        {
            if (!Guid.TryParse(request.OrderRef, out var orderRef) || orderRef == Guid.Empty)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã tham chiếu đơn hàng không hợp lệ."));
            }

            var restaurantText = request.HasRestaurantId
                ? request.RestaurantId
                : context.RequestHeaders.GetValue("x-restaurant-id");
            if (Guid.TryParse(restaurantText, out var restaurantId) && restaurantId != Guid.Empty)
            {
                scope.Select(restaurantId);
            }
            else if (db.RequiresRestaurantScope)
            {
                throw new RpcException(new Status(StatusCode.PermissionDenied, "Vui lòng xác định nhà hàng trước khi cấp mã đánh giá."));
            }

            var created = await service.CreateFeedbackAccessWithExpiry(orderRef, context.CancellationToken);
            return new FeedbackAccessReply
            {
                AccessToken = created.AccessToken,
                ExpiresAt = created.ExpiresAt.ToString("O", CultureInfo.InvariantCulture)
            };
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<FeedbackInfo> Submit(SubmitFeedbackRequest request, ServerCallContext context)
    {
        try
        {
            // The possession token, not a caller-supplied restaurant id, determines ownership.
            if (request.AccessToken.Length != 64 || !Guid.TryParse(request.OrderRef, out var tokenOrderId))
            {
                throw new RpcException(new Status(StatusCode.Unauthenticated, "Mã truy cập đánh giá không hợp lệ."));
            }

            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.AccessToken))).ToLowerInvariant();
            var now = clock.GetUtcNow().UtcDateTime;
            var accessRecord = await db.FeedbackAccesses.IgnoreQueryFilters()
                .Where(value => value.TokenHash == hash && value.OrderRef == tokenOrderId)
                .Select(value => new
                {
                    RestaurantId = EF.Property<Guid?>(value, "RestaurantId"),
                    value.UsedAt,
                    value.ExpiredAt
                })
                .SingleOrDefaultAsync(context.CancellationToken);
            var header = context.RequestHeaders.GetValue("x-restaurant-id");
            if (accessRecord is null || !accessRecord.RestaurantId.HasValue
                || (header is not null && (!Guid.TryParse(header, out var selected) || selected != accessRecord.RestaurantId)))
            {
                throw new RpcException(new Status(StatusCode.Unauthenticated, "Mã truy cập đánh giá không hợp lệ hoặc đã hết hạn."));
            }

            if (accessRecord.UsedAt.HasValue)
            {
                throw new RpcException(new Status(StatusCode.AlreadyExists, "Đơn hàng này đã được gửi đánh giá trước đó."));
            }

            if (accessRecord.ExpiredAt <= now)
            {
                throw new RpcException(new Status(StatusCode.Unauthenticated, "Mã truy cập đánh giá đã hết hạn."));
            }

            scope.Select(accessRecord.RestaurantId.Value);
            if (!Guid.TryParse(request.OrderRef, out var orderRef))
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã tham chiếu đơn hàng không hợp lệ."));
            }

            Guid? customerId = null;
            if (!string.IsNullOrEmpty(request.CustomerId) && Guid.TryParse(request.CustomerId, out var cid))
            {
                customerId = cid;
            }

            var items = new List<FeedbackItemDTO>();
            if (request.Items is not null)
            {
                foreach (var item in request.Items)
                {
                    if (Guid.TryParse(item.OrderItemRef, out var itemId))
                    {
                        items.Add(new FeedbackItemDTO
                        {
                            OrderItemRef = itemId,
                            Star = item.Star,
                            Comment = item.HasComment ? item.Comment : null
                        });
                    }
                }
            }

            var result = await service.SubmitFeedback(new SubmitFeedbackDTO
            {
                OrderRef = orderRef,
                AccessToken = request.AccessToken,
                CustomerId = customerId,
                Star = request.Star,
                Comment = request.HasComment ? request.Comment : null,
                Items = items
            }, context.CancellationToken);

            return CustomerMapping.Map(result);
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<FeedbackInfo> GetByOrder(FeedbackOrderRequest request, ServerCallContext context)
    {
        try
        {
            if (!Guid.TryParse(request.OrderRef, out var orderRef))
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã tham chiếu đơn hàng không hợp lệ."));
            }

            var feedback = await service.GetByOrder(orderRef, context.CancellationToken);
            if (feedback is null)
            {
                throw new RpcException(new Status(StatusCode.NotFound, "Không tìm thấy đánh giá cho đơn hàng này."));
            }

            return CustomerMapping.Map(feedback);
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<FeedbackStatusReply> GetOrderStatuses(FeedbackStatusRequest request, ServerCallContext context)
    {
        try
        {
            if (!Guid.TryParse(request.RestaurantId, out var restaurantId) || restaurantId == Guid.Empty)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã nhà hàng không hợp lệ."));
            }

            scope.Select(restaurantId);
            var orderRefs = new List<Guid>(request.OrderRefs.Count);
            foreach (var raw in request.OrderRefs)
            {
                if (!Guid.TryParse(raw, out var orderRef) || orderRef == Guid.Empty)
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã tham chiếu đơn hàng không hợp lệ."));
                }

                orderRefs.Add(orderRef);
            }

            var statuses = await service.GetOrderStatuses(orderRefs, context.CancellationToken);
            var reply = new FeedbackStatusReply();
            foreach (var status in statuses)
            {
                var item = new FeedbackOrderStatusInfo
                {
                    OrderRef = status.OrderRef.ToString(),
                    HasFeedback = status.HasFeedback
                };
                if (status.FeedbackId.HasValue)
                {
                    item.FeedbackId = status.FeedbackId.Value.ToString();
                }

                if (status.SubmittedAt.HasValue)
                {
                    item.SubmittedAt = status.SubmittedAt.Value.ToString("O", CultureInfo.InvariantCulture);
                }

                reply.Items.Add(item);
            }

            return reply;
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<FeedbackListReply> GetAll(FeedbackListRequest request, ServerCallContext context)
    {
        try
        {
            var (items, total) = await service.GetAll(
                request.Page,
                request.PageSize,
                request.HasStar ? request.Star : null,
                context.CancellationToken);

            var reply = new FeedbackListReply
            {
                TotalCount = total
            };

            reply.Items.AddRange(items.Select(CustomerMapping.Map));
            return reply;
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<FeedbackSummaryReply> GetSummary(Empty request, ServerCallContext context)
    {
        var summary = await service.GetSummary(context.CancellationToken);
        return new FeedbackSummaryReply
        {
            AverageRating = summary.AverageRating,
            TotalFeedbacks = summary.TotalFeedbacks,
            Star5Count = summary.Star5Count,
            Star4Count = summary.Star4Count,
            Star3Count = summary.Star3Count,
            Star2Count = summary.Star2Count,
            Star1Count = summary.Star1Count
        };
    }

    private static StatusCode MapStatusCode(int code)
    {
        return code switch
        {
            400 => StatusCode.InvalidArgument,
            401 => StatusCode.Unauthenticated,
            403 => StatusCode.PermissionDenied,
            404 => StatusCode.NotFound,
            409 => StatusCode.AlreadyExists,
            _ => StatusCode.Internal
        };
    }
}

