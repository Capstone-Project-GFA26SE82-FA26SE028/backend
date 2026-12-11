using Backend.Contracts.Catalog;
using Backend.Contracts.Restaurant;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ordering.API.Clients;
using Ordering.API.GrpcServices;
using Ordering.BLL.Implements;
using Ordering.BLL.Interfaces;
using Ordering.Common.Settings;

namespace Ordering.API.Extensions;

public static class OrderingServiceExtensions
{
    public static IServiceCollection AddOrderingServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddGrpc(options =>
        {
            options.Interceptors.Add<RestaurantIsolation.RestaurantScopeInterceptor>();
            options.Interceptors.Add<OrderingInterceptor>();
        });
        services.AddHttpContextAccessor();
        services.Configure<KitchenStationSettings>(configuration.GetSection("KitchenStationManagement"));
        services.AddGrpcClient<Backend.Contracts.Identity.UserGrpc.UserGrpcClient>(options =>
        {
            options.Address = Address(configuration, "Identity");
        });
        services.AddScoped<IKitchenStationAccess, IdentityKitchenStationAccess>();
        services.AddScoped<IKitchenStationService, KitchenStationService>();
        services.AddScoped<IKitchenAssignmentService, KitchenAssignmentService>();
        services.AddScoped<IKitchenAssignmentAccess, KitchenAssignmentAccess>();
        services.AddGrpcClient<RestaurantStaffGrpc.RestaurantStaffGrpcClient>(options =>
        {
            options.Address = Address(configuration, "Restaurant");
        });
        services.AddScoped<IKitchenTaskService, KitchenTaskService>();
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddOptions<OrderingSettings>().Bind(configuration.GetSection("Ordering"))
            .Validate(settings => settings.DependencyTimeoutSeconds is > 0 and <= 60, "Thời gian chờ dịch vụ phụ thuộc phải từ 1 đến 60 giây.")
            .Validate(settings => settings.CheckoutCashierRoleIds.Length > 0
                && settings.CheckoutCashierRoleIds.All(role => !string.IsNullOrWhiteSpace(role)),
                "Vui lòng cấu hình Ordering:CheckoutCashierRoleIds.")
            .ValidateOnStart();
        services.AddGrpcClient<TableSessionGrpc.TableSessionGrpcClient>(options =>
        {
            options.Address = Address(configuration, "Restaurant");
        });
        services.AddGrpcClient<OrderValidationGrpc.OrderValidationGrpcClient>(options =>
        {
            options.Address = Address(configuration, "Catalog");
        });
        services.AddGrpcClient<Backend.Contracts.Catalog.RecipeGrpc.RecipeGrpcClient>(options =>
        {
            options.Address = Address(configuration, "Catalog");
        });
        services.AddGrpcClient<Backend.Contracts.Inventory.StockIssueGrpc.StockIssueGrpcClient>(options =>
        {
            options.Address = Address(configuration, "Inventory");
        });
        services.AddScoped<ICookingInventoryClient, CookingInventoryClient>();
        services.AddScoped<IOrderingAccess, RestaurantOrderingAccess>();
        services.AddScoped<ICatalogOrderClient, CatalogOrderClient>();
        services.AddScoped<ICartService, CartService>();
        services.AddScoped<IOrderService, OrderService>();
        services.AddScoped<ICancellationRequestService, CancellationRequestService>();
        services.AddScoped<ICancellationRequestStaffAccess, CancellationRequestStaffAccess>();
        services.AddScoped<ITakeawayAccess, TakeawayAccess>();
        services.AddScoped<ITakeawayPaymentClient, TakeawayPaymentClient>();
        services.Configure<LalamoveSettings>(configuration.GetSection("Lalamove"));
        services.AddHttpClient<ILalamoveClient, LalamoveClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        }).RedactLoggedHeaders(_ => true);
        services.AddGrpcClient<RestaurantGrpc.RestaurantGrpcClient>(options =>
        {
            options.Address = Address(configuration, "Restaurant");
        });
        services.AddScoped<IRestaurantLocationClient, RestaurantLocationClient>();
        services.AddSingleton(configuration.GetSection("Cloudinary")
            .Get<Shared.Common.Images.CloudinarySettings>() ?? new Shared.Common.Images.CloudinarySettings());
        services.AddHttpClient<Shared.Common.Images.IImageStorage, Shared.Common.Images.CloudinaryImageStorage>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false
        });
        services.AddHostedService<Ordering.API.Workers.TakeawayReconciliationWorker>();
        services.AddGrpcClient<Backend.Contracts.Billing.OnlinePaymentGrpc.OnlinePaymentGrpcClient>(options =>
        {
            options.Address = Address(configuration, "Billing");
        });
        services.AddGrpcClient<BillingSessionGrpc.BillingSessionGrpcClient>(options =>
        {
            options.Address = Address(configuration, "Restaurant");
        });
        services.AddScoped<IBillingSessionClient, BillingSessionClient>();
        services.AddScoped<IBillingOrderService, BillingOrderService>();
        services.AddScoped<IOrderReportAccess, OrderReportAccess>();
        services.AddGrpcClient<RestaurantAccessGrpc.RestaurantAccessGrpcClient>(options =>
        {
            options.Address = Address(configuration, "Restaurant");
        });
        services.AddGrpcClient<Backend.Contracts.Billing.BillCheckoutGrpc.BillCheckoutGrpcClient>(options =>
        {
            options.Address = Address(configuration, "Billing");
        });
        services.AddScoped<ICheckoutAccess, CheckoutAccess>();
        services.AddScoped<ICheckoutReleaseAuthorization, CheckoutReleaseAuthorization>();
        services.AddScoped<ICheckoutLockService, CheckoutLockService>();
        services.AddScoped<IJointCheckoutService, JointCheckoutService>();
        return services;
    }

    private static Uri Address(IConfiguration configuration, string service)
    {
        if (!Uri.TryCreate(configuration[$"GrpcServices:{service}"], UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"Vui lòng cấu hình GrpcServices:{service}.");
        }

        return uri;
    }
}
