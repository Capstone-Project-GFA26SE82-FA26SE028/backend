using System.Globalization;
using Backend.Contracts.Customer;
using Customer.BLL.Interfaces;
using Customer.Common.DTOs;
using Customer.Common.Exceptions;
using Customer.DAL.Models;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Shared.Persistence.RestaurantIsolation;

namespace Customer.API.GrpcServices;

public sealed class CustomerGrpcService(
    ICustomerLoyaltyService service,
    CustomerDbContext db,
    RestaurantDataScope scope, IGuestCustomerScopeClient? guestScopes = null) : Backend.Contracts.Customer.CustomerGrpc.CustomerGrpcBase
{
    public override async Task<GuestCustomerReply> GetOrCreateForGuest(GuestCustomerRequest request, ServerCallContext context)
    {
        if (guestScopes is null || !Guid.TryParse(request.TableSessionId, out var sessionId) || sessionId == Guid.Empty
            || request.Phone.Length != 10 || request.Phone[0] != '0' || request.Phone[1] == '0'
            || request.Phone.Any(value => value < '0' || value > '9'))
        {
            throw new RpcException(new Status(guestScopes is null ? StatusCode.Unavailable : StatusCode.InvalidArgument,
                "Yêu cầu phiên bàn và số điện thoại 10 chữ số hợp lệ."));
        }

        var restaurantId = await guestScopes.Resolve(sessionId, request.Phone, context.CancellationToken);
        var header = ReadRestaurantHeader(context);
        if ((scope.RestaurantId.HasValue && scope.RestaurantId != restaurantId)
            || (header.HasValue && header != restaurantId))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Nhà hàng không khớp với phiên bàn đã xác minh."));
        }

        scope.Select(restaurantId);
        try
        {
            var customer = await service.GetOrCreate(new CreateCustomerDTO
            {
                PhoneNumber = request.Phone
            }, context.CancellationToken);
            return new GuestCustomerReply
            {
                RestaurantId = restaurantId.ToString(),
                Customer = CustomerMapping.Map(customer)
            };
        }
        catch (CustomerException error)
        {
            throw new RpcException(new Status(MapStatusCode(error.StatusCode), error.Message));
        }
    }

    public override async Task<CustomerInfo> GetOrCreate(CreateCustomerRequest request, ServerCallContext context)
    {
        try
        {
            if (!scope.RestaurantId.HasValue && request.HasRestaurantId
                && Guid.TryParse(request.RestaurantId, out var restaurantId) && restaurantId != Guid.Empty)
            {
                scope.Select(restaurantId);
            }

            var customer = await service.GetOrCreate(new CreateCustomerDTO
            {
                PhoneNumber = request.Phone,
                CustomerName = request.Name
            }, context.CancellationToken);

            return CustomerMapping.Map(customer);
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<CustomerInfo> GetByPhone(PhoneRequest request, ServerCallContext context)
    {
        try
        {
            var customer = await service.GetByPhone(request.Phone, context.CancellationToken);
            if (customer is null)
            {
                throw new RpcException(new Status(StatusCode.NotFound, "Không tìm thấy khách hàng."));
            }

            return CustomerMapping.Map(customer);
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<CustomerInfo> GetById(CustomerIdRequest request, ServerCallContext context)
    {
        try
        {
            if (!Guid.TryParse(request.CustomerId, out var id))
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã khách hàng không hợp lệ."));
            }

            if (!scope.RestaurantId.HasValue && request.HasRestaurantId
                && Guid.TryParse(request.RestaurantId, out var restaurantId) && restaurantId != Guid.Empty)
            {
                scope.Select(restaurantId);
            }
            else
            {
                await SelectCustomerScopeAsync(id, context);
            }

            var customer = await service.GetById(id, context.CancellationToken);
            if (customer is null)
            {
                throw new RpcException(new Status(StatusCode.NotFound, "Không tìm thấy khách hàng."));
            }

            return CustomerMapping.Map(customer);
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<LoyaltyTierListReply> GetTiers(Empty request, ServerCallContext context)
    {
        var tiers = await service.GetTiers(context.CancellationToken);
        var reply = new LoyaltyTierListReply();
        reply.Items.AddRange(tiers.Select(CustomerMapping.Map));
        return reply;
    }

    public override async Task<EarnPointsReply> EarnPoints(EarnPointsRequest request, ServerCallContext context)
    {
        try
        {
            if (!Guid.TryParse(request.CustomerId, out var customerId) || customerId == Guid.Empty
                || !Guid.TryParse(request.BillId, out var billId) || billId == Guid.Empty)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã khách hàng hoặc mã hóa đơn không hợp lệ."));
            }

            if (!decimal.TryParse(request.FinalAmount, NumberStyles.Number, CultureInfo.InvariantCulture, out var finalAmount))
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Số tiền thanh toán không hợp lệ."));
            }

            await SelectCustomerScopeAsync(customerId, context);

            var result = await service.EarnPoints(new LoyaltyEarnRequestDTO
            {
                CustomerId = customerId,
                BillId = billId,
                FinalAmount = finalAmount
            }, context.CancellationToken);

            return new EarnPointsReply
            {
                PointsEarned = result.PointsEarned,
                NewTotalPoints = result.NewTotalPoints,
                LoyaltyTierName = result.LoyaltyTierName,
                TierUpgraded = result.TierUpgraded
            };
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<ReservePointsReply> ReservePoints(ReservePointsRequest request, ServerCallContext context)
    {
        try
        {
            if (!Guid.TryParse(request.CustomerId, out var customerId) || customerId == Guid.Empty
                || !Guid.TryParse(request.BillId, out var billId) || billId == Guid.Empty)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã khách hàng hoặc mã hóa đơn không hợp lệ."));
            }

            await SelectCustomerScopeAsync(customerId, context);

            var result = await service.ReservePoints(new PointReservationRequestDTO
            {
                CustomerId = customerId,
                BillId = billId,
                Points = request.Points
            }, context.CancellationToken);

            return new ReservePointsReply
            {
                PointReservationId = result.PointReservationId.ToString(),
                ReservedPoints = result.ReservedPoints,
                DiscountAmount = result.DiscountAmount.ToString("0.##", CultureInfo.InvariantCulture),
                RemainingPoints = result.RemainingPoints
            };
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<Empty> CommitPoints(BillIdRequest request, ServerCallContext context)
    {
        try
        {
            if (!Guid.TryParse(request.BillId, out var billId) || billId == Guid.Empty)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã hóa đơn không hợp lệ."));
            }

            if (!await SelectReservationScopeAsync(billId, context))
            {
                return new Empty();
            }

            await service.CommitPoints(billId, context.CancellationToken);
            return new Empty();
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<Empty> CancelPoints(BillIdRequest request, ServerCallContext context)
    {
        try
        {
            if (!Guid.TryParse(request.BillId, out var billId) || billId == Guid.Empty)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã hóa đơn không hợp lệ."));
            }

            if (!await SelectReservationScopeAsync(billId, context))
            {
                return new Empty();
            }

            await service.CancelPoints(billId, context.CancellationToken);
            return new Empty();
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<LoyaltyTierListReply> GetRestaurantTiers(RestaurantTierListRequest request, ServerCallContext context)
    {
        try
        {
            if (!Guid.TryParse(request.RestaurantId, out var restaurantId))
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã nhà hàng không hợp lệ."));
            }

            var tiers = await service.GetTiersByRestaurant(restaurantId, context.CancellationToken);
            var reply = new LoyaltyTierListReply();
            reply.Items.AddRange(tiers.Select(CustomerMapping.Map));
            return reply;
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<LoyaltyTierInfo> CreateTier(CreateLoyaltyTierRequest request, ServerCallContext context)
    {
        try
        {
            if (!Guid.TryParse(request.RestaurantId, out var restaurantId))
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã nhà hàng không hợp lệ."));
            }

            decimal.TryParse(request.RequiredSpend, out var requiredSpend);
            decimal.TryParse(request.DiscountPercent, out var discountPercent);

            var tier = await service.CreateTier(restaurantId, new SaveLoyaltyTierDTO
            {
                LoyaltyTierCode = request.LoyaltyTierCode,
                LoyaltyTierName = request.LoyaltyTierName,
                RequiredSpend = requiredSpend,
                DiscountPercent = discountPercent
            }, context.CancellationToken);

            return CustomerMapping.Map(tier);
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<LoyaltyTierInfo> UpdateTier(UpdateLoyaltyTierRequest request, ServerCallContext context)
    {
        try
        {
            if (!Guid.TryParse(request.RestaurantId, out var restaurantId))
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã nhà hàng không hợp lệ."));
            }

            if (!Guid.TryParse(request.LoyaltyTierId, out var tierId))
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã hạng thành viên không hợp lệ."));
            }

            decimal.TryParse(request.RequiredSpend, out var requiredSpend);
            decimal.TryParse(request.DiscountPercent, out var discountPercent);

            var tier = await service.UpdateTier(restaurantId, tierId, new SaveLoyaltyTierDTO
            {
                LoyaltyTierId = tierId,
                LoyaltyTierCode = request.LoyaltyTierCode,
                LoyaltyTierName = request.LoyaltyTierName,
                RequiredSpend = requiredSpend,
                DiscountPercent = discountPercent
            }, context.CancellationToken);

            return CustomerMapping.Map(tier);
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<Empty> DeleteTier(DeleteLoyaltyTierRequest request, ServerCallContext context)
    {
        try
        {
            if (!Guid.TryParse(request.RestaurantId, out var restaurantId))
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã nhà hàng không hợp lệ."));
            }

            if (!Guid.TryParse(request.LoyaltyTierId, out var tierId))
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã hạng thành viên không hợp lệ."));
            }

            await service.DeleteTier(restaurantId, tierId, context.CancellationToken);
            return new Empty();
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<LoyaltyPolicyInfo> GetRestaurantPolicy(RestaurantPolicyRequest request, ServerCallContext context)
    {
        try
        {
            if (!Guid.TryParse(request.RestaurantId, out var restaurantId))
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã nhà hàng không hợp lệ."));
            }

            var policy = await service.GetPolicyByRestaurant(restaurantId, context.CancellationToken);
            return CustomerMapping.Map(policy);
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<LoyaltyPolicyInfo> SavePolicy(SaveLoyaltyPolicyRequest request, ServerCallContext context)
    {
        try
        {
            if (!Guid.TryParse(request.RestaurantId, out var restaurantId))
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã nhà hàng không hợp lệ."));
            }

            decimal.TryParse(request.SpendPerPoint, NumberStyles.Number, CultureInfo.InvariantCulture, out var spendPerPoint);
            decimal.TryParse(request.MoneyPerRedeemedPoint, NumberStyles.Number, CultureInfo.InvariantCulture, out var moneyPerPoint);

            var policy = await service.SavePolicy(restaurantId, new SaveLoyaltyPolicyDTO
            {
                SpendPerPoint = spendPerPoint,
                MoneyPerRedeemedPoint = moneyPerPoint
            }, context.CancellationToken);

            return CustomerMapping.Map(policy);
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    public override async Task<CustomerListReply> GetRestaurantCustomers(CustomerListRequest request, ServerCallContext context)
    {
        try
        {
            if (!Guid.TryParse(request.RestaurantId, out var restaurantId) || restaurantId == Guid.Empty)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã nhà hàng không hợp lệ."));
            }

            var headerRestaurantId = ReadRestaurantHeader(context);
            if (headerRestaurantId.HasValue && headerRestaurantId.Value != restaurantId)
            {
                throw new RpcException(new Status(StatusCode.PermissionDenied, "Mã nhà hàng không khớp với phiên đang thao tác."));
            }

            if (!scope.RestaurantId.HasValue)
            {
                scope.Select(restaurantId);
            }
            else if (scope.RestaurantId.Value != restaurantId)
            {
                throw new RpcException(new Status(StatusCode.PermissionDenied, "Mã nhà hàng không khớp với phiên đang thao tác."));
            }

            var page = request.Page <= 0 ? 1 : request.Page;
            var pageSize = request.PageSize <= 0 ? 20 : request.PageSize;
            var (items, total) = await service.GetAllByRestaurant(
                restaurantId,
                page,
                pageSize,
                request.HasKeyword ? request.Keyword : null,
                context.CancellationToken);

            var reply = new CustomerListReply
            {
                TotalCount = total,
                Page = page,
                PageSize = pageSize
            };
            reply.Items.AddRange(items.Select(CustomerMapping.Map));
            return reply;
        }
        catch (CustomerException ex)
        {
            throw new RpcException(new Status(MapStatusCode(ex.StatusCode), ex.Message));
        }
    }

    private async Task SelectCustomerScopeAsync(Guid customerId, ServerCallContext context)
    {
        var headerRestaurantId = ReadRestaurantHeader(context);
        if (scope.RestaurantId.HasValue)
        {
            if (headerRestaurantId.HasValue && headerRestaurantId.Value != scope.RestaurantId.Value)
            {
                throw new RpcException(new Status(StatusCode.PermissionDenied, "Khách hàng không thuộc nhà hàng đang thao tác."));
            }

            return;
        }

        if (!db.RequiresRestaurantScope)
        {
            return;
        }

        var owner = await db.Customers.IgnoreQueryFilters()
            .Where(c => c.CustomerId == customerId)
            .Select(c => new
            {
                c.CustomerId,
                RestaurantId = EF.Property<Guid?>(c, "RestaurantId")
            })
            .SingleOrDefaultAsync(context.CancellationToken);
        if (owner is null)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Không tìm thấy khách hàng."));
        }

        if (headerRestaurantId.HasValue && owner.RestaurantId.HasValue && headerRestaurantId.Value != owner.RestaurantId.Value)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Khách hàng không thuộc nhà hàng đang thao tác."));
        }

        var targetRestaurantId = owner.RestaurantId ?? headerRestaurantId;
        if (!targetRestaurantId.HasValue || targetRestaurantId.Value == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Vui lòng xác định nhà hàng của khách hàng trước khi thao tác điểm."));
        }

        scope.Select(targetRestaurantId.Value);
    }

    private async Task<bool> SelectReservationScopeAsync(Guid billId, ServerCallContext context)
    {
        var headerRestaurantId = ReadRestaurantHeader(context);
        if (scope.RestaurantId.HasValue)
        {
            if (headerRestaurantId.HasValue && headerRestaurantId.Value != scope.RestaurantId.Value)
            {
                throw new RpcException(new Status(StatusCode.PermissionDenied, "Yêu cầu giữ điểm không thuộc nhà hàng đang thao tác."));
            }

            return true;
        }

        if (!db.RequiresRestaurantScope)
        {
            return true;
        }

        var reservation = await db.PointReservations.IgnoreQueryFilters()
            .Where(r => r.BillRef == billId && r.Status == "Pending")
            .Select(r => new
            {
                r.PointReservationId,
                RestaurantId = EF.Property<Guid?>(r, "RestaurantId")
            })
            .FirstOrDefaultAsync(context.CancellationToken);
        if (reservation is null)
        {
            return false;
        }

        if (headerRestaurantId.HasValue && reservation.RestaurantId.HasValue && headerRestaurantId.Value != reservation.RestaurantId.Value)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Yêu cầu giữ điểm không thuộc nhà hàng đang thao tác."));
        }

        var targetRestaurantId = reservation.RestaurantId ?? headerRestaurantId;
        if (!targetRestaurantId.HasValue || targetRestaurantId.Value == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Vui lòng xác định nhà hàng của giao dịch điểm."));
        }

        scope.Select(targetRestaurantId.Value);
        return true;
    }

    private static Guid? ReadRestaurantHeader(ServerCallContext context)
    {
        var raw = context.RequestHeaders.GetValue("x-restaurant-id");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!Guid.TryParse(raw, out var restaurantId) || restaurantId == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Mã nhà hàng trong yêu cầu không hợp lệ."));
        }

        return restaurantId;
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

