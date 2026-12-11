using System.Reflection;
using Microsoft.Extensions.Options;
using Restaurant.BLL.Implements;
using Restaurant.BLL.Interfaces;
using Restaurant.Common.DTOs;
using Restaurant.Common.Exceptions;
using Restaurant.Common.Settings;
using Restaurant.DAL.Interfaces;
using Restaurant.DAL.Models;
using Xunit;

namespace Restaurant.Tests;

public sealed class BillingSessionServiceTests
{
    [Fact]
    public async Task BillingReadAllowsClosedSessionButOrderingLookupStillRequiresOpenSession()
    {
        var restaurantId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var customerRef = Guid.NewGuid();
        var session = new TableSession
        {
            TableSessionId = sessionId,
            Status = "Closed",
            ClosedAt = DateTime.UtcNow,
            LoyaltyCustomerRef = customerRef,
            SessionTables =
            [
                new SessionTable
                {
                    Table = new Table
                    {
                        Area = new Area { RestaurantId = restaurantId }
                    }
                }
            ]
        };
        var sessions = DispatchProxy.Create<ITableSessionRepository, SessionRepositoryStub>();
        ((SessionRepositoryStub)(object)sessions).Session = session;
        var service = new BillingSessionService(new CurrentScope(restaurantId), sessions,
            Options.Create(new BillingReadSettings { ReaderRoleIds = ["cashier"] }));

        var billingInfo = await service.GetForBilling(sessionId, default);
        Assert.Equal(restaurantId, billingInfo.RestaurantId);
        Assert.Equal(customerRef, billingInfo.CustomerRef);

        var error = await Assert.ThrowsAsync<ManagementException>(() => service.GetById(sessionId, default));
        Assert.Equal("Phiên bàn chưa được mở hoặc đã đóng.", error.Message);
    }

    public class SessionRepositoryStub : DispatchProxy
    {
        public TableSession? Session { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(ITableSessionRepository.GetForBillingAsync))
            {
                return Task.FromResult(Session);
            }

            throw new NotSupportedException($"Unexpected repository call: {targetMethod?.Name}");
        }
    }

    private sealed class CurrentScope(Guid restaurantId) : ICurrentRestaurantScopeService
    {
        public Task<RestaurantReportContextDto> GetReportContext(Guid id, CancellationToken ct)
        {
            throw new NotSupportedException();
        }

        public Task<CurrentRestaurantScopeDto> GetCurrentScope(Guid? id, CancellationToken ct)
        {
            return Task.FromResult(new CurrentRestaurantScopeDto
            {
                RoleId = "cashier",
                RestaurantIds = [restaurantId]
            });
        }
    }
}
