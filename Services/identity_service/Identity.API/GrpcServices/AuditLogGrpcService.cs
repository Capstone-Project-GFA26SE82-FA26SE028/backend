using Shared.Common.Pagination;
using Backend.Contracts.Identity;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Identity.BLL.Interfaces;
using Identity.Common.DTOs;

namespace Identity.API.GrpcServices;

public sealed class AuditLogGrpcService(IAuditLogService service) : AuditLogGrpc.AuditLogGrpcBase
{
    public override async Task<AuditLogListReply> ListAuditLogs(ActivityListRequest request, ServerCallContext context)
    {
        var actor = await GrpcAuthentication.RequireUser(context);
        Guid? userId = request.HasUserId ? ParseId(request.UserId) : null;
        var response = await service.GetAll(actor.UserId, request.Page, request.PageSize, userId, context.CancellationToken, new AuditLogFilter
        {
            Search = request.HasSearch ? request.Search : null,
            Action = request.HasAction ? request.Action : null,
            FromUtc = request.FromUtc?.ToDateTime(),
            ToUtc = request.ToUtc?.ToDateTime(),
            RestaurantId = request.HasRestaurantId ? ParseId(request.RestaurantId) : null,
            IncludeTargetName = request.IncludeTargetName
        });
        var reply = new AuditLogListReply
        {
            StatusCode = response.StatusCode,
            Message = response.Message ?? "",
            IsSuccess = response.IsSuccess
        };

        if (response.Result is PagedResult<AuditLogDTO> page)
        {
            reply.TotalCount = page.TotalCount;
            reply.Page = page.Page;
            reply.PageSize = page.PageSize;
            foreach (var item in page.Items)
            {
                var info = new AuditLogInfo
                {
                    AuditLogId = item.AuditLogId.ToString(),
                    CreatedAt = Timestamp.FromDateTime(item.CreatedAt)
                };

                if (item.UserId is { } auditUserId)
                {
                    info.UserId = auditUserId.ToString();
                }

                if (item.Action is { } action)
                {
                    info.Action = action;
                }

                if (item.EntityName is { } entityName)
                {
                    info.EntityName = entityName;
                }

                if (item.TargetName is { } targetName)
                {
                    info.TargetName = targetName;
                }

                if (item.EntityId is { } entityId)
                {
                    info.EntityId = entityId;
                }

                if (item.OldValue is { } oldValue)
                {
                    info.OldValue = oldValue;
                }

                if (item.NewValue is { } newValue)
                {
                    info.NewValue = newValue;
                }

                if (item.IpAddress is { } ipAddress)
                {
                    info.IpAddress = ipAddress;
                }

                if (item.FullName is not null)
                {
                    info.FullName = item.FullName;
                }

                if (item.UserName is not null)
                {
                    info.UserName = item.UserName;
                }

                if (item.Email is not null)
                {
                    info.Email = item.Email;
                }

                if (item.AvatarUrl is not null)
                {
                    info.AvatarUrl = item.AvatarUrl;
                }

                reply.Items.Add(info);
            }
        }

        return reply;
    }

    public override async Task<ActivityStaffNamesReply> GetActivityStaffNames(
        StaffProfilesRequest request, ServerCallContext context)
    {
        var actor = await GrpcAuthentication.RequireUser(context);
        if (request.UserIds.Count > 100)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Chỉ tra cứu tối đa 100 nhân viên mỗi lần."));
        }

        var names = await service.GetActivityStaffNames(actor.UserId, ParseId(request.RestaurantId),
            request.UserIds.Select(ParseId).Distinct().ToArray(), context.CancellationToken);
        if (names is null)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Không có quyền xem nhân viên của nhà hàng."));
        }

        var reply = new ActivityStaffNamesReply();
        reply.Items.AddRange(names.Select(name => new ActivityStaffName
        {
            UserId = name.Key.ToString(),
            DisplayName = name.Value
        }));
        return reply;
    }

    private static Guid ParseId(string value)
    {
        return Guid.TryParse(value, out var id) && id != Guid.Empty
        ? id : throw new RpcException(new Status(StatusCode.InvalidArgument, "ID người dùng không hợp lệ."));
    }
}
