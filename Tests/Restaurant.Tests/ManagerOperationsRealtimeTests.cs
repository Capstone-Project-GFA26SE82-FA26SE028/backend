using ApiGateway.Controllers.IdentityController;
using ApiGateway.Controllers.RestaurantManagement;
using ApiGateway.DTOs;
using ApiGateway.DTOs.Identity;
using ApiGateway.DTOs.Restaurant;
using ApiGateway.Realtime;
using Backend.Contracts.Identity;
using Backend.Contracts.Restaurant;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Restaurant.Tests;

public sealed class ManagerOperationsRealtimeTests
{
    [Fact]
    public async Task UserRestaurantStaffAndTransferControllersPublishStaffActivityEvents()
    {
        var restaurantA = Guid.NewGuid();
        var restaurantB = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var publisher = new RecordingStaffPublisher();
        var context = new ControllerContext { HttpContext = new DefaultHttpContext() };

        var users = new UserController(new FakeUserClient(userId, restaurantA), publisher)
        {
            ControllerContext = context
        };
        await users.Create(new CreateUserDTO
        {
            UserName = "waiter1",
            Email = "waiter1@test.local",
            Password = "Password1!",
            FullName = "Waiter 1",
            RoleId = "waiter",
            RestaurantId = restaurantA
        }, CancellationToken.None);
        await users.Update(userId, new UpdateUserDTO
        {
            UserName = "waiter1",
            Email = "waiter1@test.local",
            FullName = "Waiter One"
        }, CancellationToken.None);
        await users.SetStatus(userId, new StatusDTO { IsActive = false }, CancellationToken.None);
        await users.SetRole(userId, new RoleDTO { RoleId = "cashier" }, CancellationToken.None);

        var staff = new RestaurantStaffController(new FakeRestaurantStaffClient(restaurantA, userId), publisher)
        {
            ControllerContext = context
        };
        await staff.Create(restaurantA, new AssignRestaurantStaffDto { UserIdRef = userId }, CancellationToken.None);
        await staff.Delete(restaurantA, userId, CancellationToken.None);

        var transfers = new StaffTransferController(new FakeStaffTransferClient(userId, restaurantA, restaurantB), publisher)
        {
            ControllerContext = context
        };
        await transfers.Create(
            userId,
            new TransferRestaurantBody { RestaurantId = restaurantB },
            Guid.NewGuid().ToString(),
            CancellationToken.None);

        Assert.Equal(8, publisher.WaiterEvents.Count);
        Assert.All(publisher.WaiterEvents, e => Assert.Equal("staff-activity", e.Scope));
        Assert.Equal(
            [
                "user_created",
                "user_updated",
                "user_deactivated",
                "user_role_updated",
                "staff_assigned",
                "staff_removed",
                "staff_transferred_out",
                "staff_transferred_in"
            ],
            publisher.WaiterEvents.Select(e => e.Action).ToArray());

        for (var i = 0; i < 7; i++)
        {
            Assert.Equal(restaurantA, publisher.WaiterEvents[i].RestaurantId);
        }

        Assert.Equal(restaurantB, publisher.WaiterEvents[7].RestaurantId);
    }

    private static AsyncUnaryCall<T> Wrap<T>(T value)
    {
        return new AsyncUnaryCall<T>(
            Task.FromResult(value),
            Task.FromResult(new Metadata()),
            () => Status.DefaultSuccess,
            () => new Metadata(),
            () => { });
    }

    private sealed class RecordingStaffPublisher : IRestaurantStaffRealtimePublisher
    {
        public List<RestaurantStaffRealtimeEvent> WaiterEvents { get; } = [];

        public Task PublishWaiterUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct)
        {
            WaiterEvents.Add(payload);
            return Task.CompletedTask;
        }

        public Task PublishCashierUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;

        public Task PublishInventoryUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeUserClient(Guid userId, Guid restaurantId) : UserGrpc.UserGrpcClient
    {
        private UserReply Build(int statusCode = 200) => new()
        {
            IsSuccess = true,
            StatusCode = statusCode,
            Message = "OK",
            Result = new UserInfo
            {
                UserId = userId.ToString(),
                RestaurantId = restaurantId.ToString(),
                RoleId = "waiter",
                UserName = "waiter1",
                Email = "waiter1@test.local",
                IsActive = true
            }
        };

        public override AsyncUnaryCall<UserReply> CreateUserAsync(CreateUserRequest request, CallOptions options) => Wrap(Build(201));
        public override AsyncUnaryCall<UserReply> UpdateUserAsync(UpdateUserRequest request, CallOptions options) => Wrap(Build());
        public override AsyncUnaryCall<UserReply> SetUserStatusAsync(SetUserStatusRequest request, CallOptions options) => Wrap(Build());
        public override AsyncUnaryCall<UserReply> SetUserRoleAsync(SetUserRoleRequest request, CallOptions options) => Wrap(Build());
    }

    private sealed class FakeRestaurantStaffClient(Guid restaurantId, Guid userId) : RestaurantStaffGrpc.RestaurantStaffGrpcClient
    {
        private RestaurantStaffInfo Build(bool isActive) => new()
        {
            RestaurantId = restaurantId.ToString(),
            UserIdRef = userId.ToString(),
            IsActive = isActive
        };

        public override AsyncUnaryCall<RestaurantStaffInfo> CreateAsync(RestaurantStaffRequest request, CallOptions options)
            => Wrap(Build(true));

        public override AsyncUnaryCall<RestaurantStaffInfo> DeleteAsync(RestaurantStaffRequest request, CallOptions options)
            => Wrap(Build(false));
    }

    private sealed class FakeStaffTransferClient(Guid userId, Guid sourceId, Guid targetId) : StaffTransferGrpc.StaffTransferGrpcClient
    {
        public override AsyncUnaryCall<StaffTransferReply> CreateAsync(CreateStaffTransferRequest request, CallOptions options)
        {
            return Wrap(new StaffTransferReply
            {
                IsSuccess = true,
                StatusCode = 200,
                Message = "OK",
                Result = new StaffTransferInfo
                {
                    Id = request.TransferId,
                    UserId = userId.ToString(),
                    SourceRestaurantId = sourceId.ToString(),
                    TargetRestaurantId = targetId.ToString(),
                    Status = "Completed",
                    Message = "OK"
                }
            });
        }
    }
}
