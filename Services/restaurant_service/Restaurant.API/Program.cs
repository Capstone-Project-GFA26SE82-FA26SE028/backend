using Restaurant.DAL.Extensions;
using Restaurant.DAL.Models;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IRestaurantDataScopeService, Restaurant.BLL.Implements.RestaurantDataScopeService>();

builder.Services.AddGrpc(options =>
{
    options.Interceptors.Add<Restaurant.API.Management.ManagementInterceptor>();
}).AddServiceOptions<Restaurant.API.GrpcServices.RestaurantRegistrationGrpcService>(options =>
{
    options.MaxReceiveMessageSize = 3 * Shared.Common.Images.CloudinaryImageStorage.MaxImageBytes + 131072;
});
builder.Services.AddHttpContextAccessor();
builder.Services.Configure<Restaurant.Common.Settings.BillingReadSettings>(builder.Configuration.GetSection("BillingRead"));
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IBillingSessionService, Restaurant.BLL.Implements.BillingSessionService>();
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.Configure<Restaurant.Common.Settings.ReservationSettings>(builder.Configuration.GetSection("Reservations"));
builder.Services.Configure<Restaurant.Common.Settings.RestaurantStaffSettings>(builder.Configuration.GetSection("RestaurantStaff"));
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IStaffProfiles, Restaurant.API.Management.StaffProfilesClient>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IStaffIdentity, Restaurant.API.Management.IdentityStaffAccess>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IReservationAccess, Restaurant.BLL.Implements.ReservationAccess>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IReservationService, Restaurant.BLL.Implements.ReservationService>();
builder.Services.AddHttpClient<Restaurant.BLL.Interfaces.IReservationExpirationRealtimeDispatcher, Restaurant.API.Reservations.GatewayReservationRealtimeDispatcher>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(5);
});
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IReservationExpirationService, Restaurant.BLL.Implements.ReservationExpirationService>();
builder.Services.AddHostedService<Restaurant.API.Reservations.ReservationExpirationWorker>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.ITableSessionOrderAccess, Restaurant.API.Management.IdentityTableSessionOrderAccess>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IGuestAccessService, Restaurant.BLL.Implements.GuestAccessService>();
builder.Services.Configure<Restaurant.Common.Settings.ServiceRequestSettings>(builder.Configuration.GetSection("ServiceRequests"));
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IServiceRequestService, Restaurant.BLL.Implements.ServiceRequestService>();
builder.Services.AddOptions<Restaurant.Common.Settings.GuestAccessSettings>()
    .Bind(builder.Configuration.GetSection("GuestAccess"))
    .Validate(x => double.IsFinite(x.LifetimeHours) && x.LifetimeHours > 0 && x.LifetimeHours <= 8760,
        "GuestAccess:LifetimeHours phải lớn hơn 0 và không vượt quá 8760.")
    .ValidateOnStart();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IManagementAccess, Restaurant.API.Management.IdentityManagementAccess>();
builder.Services.AddScoped<Restaurant.BLL.Implements.RestaurantService>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IRestaurantService>(provider =>
    provider.GetRequiredService<Restaurant.BLL.Implements.RestaurantService>());
builder.Services.AddScoped<Restaurant.BLL.Implements.RestaurantRegistrationService>();
builder.Services.AddScoped<Restaurant.DAL.Interfaces.IRestaurantRegistrationRepository, Restaurant.DAL.Implements.RestaurantRegistrationRepository>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IRestaurantApplicantClient, Restaurant.API.Management.RestaurantApplicantClient>();
builder.Services.AddGrpcClient<Backend.Contracts.Identity.RestaurantApplicantGrpc.RestaurantApplicantGrpcClient>(options =>
{
    options.Address = new Uri(builder.Configuration["GrpcServices:Identity"]
        ?? throw new InvalidOperationException("Vui lòng cấu hình GrpcServices:Identity."));
});
builder.Services.AddScoped<Restaurant.BLL.Interfaces.ILayoutManagementAccess, Restaurant.BLL.Implements.LayoutManagementAccess>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IAreaService, Restaurant.BLL.Implements.AreaService>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.ITableService, Restaurant.BLL.Implements.TableService>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IQrService, Restaurant.BLL.Implements.QrService>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.ITableSessionService, Restaurant.BLL.Implements.TableSessionService>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IVerifiedPaymentClient, Restaurant.API.Management.VerifiedPaymentClient>();
builder.Services.AddHostedService<Restaurant.API.Workers.PaidSessionClosureWorker>();
builder.Services.Configure<Restaurant.Common.Settings.QrSettings>(builder.Configuration.GetSection("Qr"));
builder.Services.AddSingleton(builder.Configuration.GetSection("Cloudinary")
    .Get<Shared.Common.Images.CloudinarySettings>() ?? new Shared.Common.Images.CloudinarySettings());
builder.Services.AddHttpClient<Shared.Common.Images.IImageStorage, Shared.Common.Images.CloudinaryImageStorage>()
    .ConfigurePrimaryHttpMessageHandler(() =>
{
    return new HttpClientHandler
    {
        AllowAutoRedirect = false
    };
});
builder.Services.AddHttpClient<Restaurant.BLL.Interfaces.IRestaurantRegistrationDocuments, Restaurant.API.Management.CloudinaryRegistrationDocuments>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
    client.MaxResponseContentBufferSize = Shared.Common.Images.CloudinaryImageStorage.MaxImageBytes + 65536;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false
});
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IQrImageStore, Restaurant.BLL.Implements.QrImageStore>();
builder.Services.AddGrpcClient<Backend.Contracts.Identity.AccessGrpc.AccessGrpcClient>(options =>
{
    options.Address = new Uri(builder.Configuration["GrpcServices:Identity"]
        ?? throw new InvalidOperationException("Vui lòng cấu hình GrpcServices:Identity."));
});

builder.Services.AddGrpcClient<Backend.Contracts.Identity.UserGrpc.UserGrpcClient>(options =>
{
    options.Address = new Uri(builder.Configuration["GrpcServices:Identity"]
        ?? throw new InvalidOperationException("Vui lòng cấu hình GrpcServices:Identity."));
});

builder.Services.AddScoped<Restaurant.BLL.Interfaces.IPaymentRequestOrderClient, Restaurant.API.Management.PaymentRequestOrderClient>();
builder.Services.AddGrpcClient<Backend.Contracts.Billing.PaymentSettlementGrpc.PaymentSettlementGrpcClient>(options =>
{
    options.Address = new Uri(builder.Configuration["GrpcServices:Billing"]
        ?? throw new InvalidOperationException("Vui lòng cấu hình GrpcServices:Billing."));
});
builder.Services.AddGrpcClient<Backend.Contracts.Ordering.BillingOrderGrpc.BillingOrderGrpcClient>(options =>
{
    options.Address = new Uri(builder.Configuration["GrpcServices:Ordering"]
        ?? throw new InvalidOperationException("Vui lòng cấu hình GrpcServices:Ordering."));
});

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("Vui lòng cấu hình ConnectionStrings:DefaultConnection trong appsettings.json hoặc biến môi trường.");
}

builder.Services.AddRestaurantPersistence(connectionString);

builder.Services.AddScoped<Restaurant.BLL.Interfaces.IRestaurantStaffService, Restaurant.BLL.Implements.RestaurantStaffService>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.ICurrentRestaurantScopeService, Restaurant.BLL.Implements.CurrentRestaurantScopeService>();

builder.Services.AddScoped<Shared.Persistence.RestaurantIsolation.RestaurantDataScope>();
builder.Services.AddGrpcClient<Backend.Contracts.Notifications.NotificationGrpc.NotificationGrpcClient>(options =>
{
    options.Address = new Uri(builder.Configuration["GrpcServices:Identity"]
        ?? throw new InvalidOperationException("Vui lòng cấu hình GrpcServices:Identity."));
});
Shared.Common.Messaging.RabbitMqServiceCollectionExtensions.AddRabbitMqMessaging(builder.Services, builder.Configuration);
builder.Services.AddHostedService<RestaurantIsolation.NotificationOutboxWorker<RestaurantDbContext>>();
builder.Services.AddHostedService<RestaurantIsolation.CashierRealtimeOutboxWorker<RestaurantDbContext>>();
builder.Services.AddHttpClient("CashierRealtime", client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
}).RedactLoggedHeaders(_ => true);


builder.Services.AddScoped<Restaurant.DAL.Interfaces.IStaffTransferReceiptRepository, Restaurant.DAL.Implements.StaffTransferReceiptRepository>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IStaffTransferReceiptService, Restaurant.BLL.Implements.StaffTransferReceiptService>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IStaffTransferGuard, Restaurant.API.Management.StaffTransferGuardClient>();
builder.Services.AddGrpcClient<Backend.Contracts.Ordering.StaffTransferGuardGrpc.StaffTransferGuardGrpcClient>(options =>
{
    options.Address = new Uri(builder.Configuration["GrpcServices:Ordering"]
        ?? throw new InvalidOperationException("Vui lòng cấu hình GrpcServices:Ordering."));
});

builder.Services.AddScoped<Restaurant.DAL.Interfaces.ITableTransferSessionRepository, Restaurant.DAL.Implements.TableTransferSessionRepository>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.ITableTransferSessionService, Restaurant.BLL.Implements.TableTransferSessionService>();
builder.Services.AddScoped<Restaurant.BLL.Interfaces.IGuestLoyaltyCustomerClient, Restaurant.API.Management.GuestLoyaltyCustomerClient>();
builder.Services.AddGrpcClient<Backend.Contracts.Customer.CustomerGrpc.CustomerGrpcClient>(options =>
{
    options.Address = new Uri(builder.Configuration["GrpcServices:Customer"] ?? "https://localhost:5005");
});

var app = builder.Build();
app.MapGrpcService<Restaurant.API.GrpcServices.TableTransferSessionGrpcService>();
app.MapGrpcService<Restaurant.API.GrpcServices.StaffTransferReceiptGrpcService>();

app.MapGrpcService<Restaurant.API.GrpcServices.RestaurantGrpcService>();
app.MapGrpcService<Restaurant.API.GrpcServices.RestaurantRegistrationGrpcService>();
app.MapGrpcService<Restaurant.API.GrpcServices.AreaGrpcService>();
app.MapGrpcService<Restaurant.API.GrpcServices.TableGrpcService>();
app.MapGrpcService<Restaurant.API.GrpcServices.QrGrpcService>();
app.MapGrpcService<Restaurant.API.GrpcServices.TableSessionGrpcService>();
app.MapGrpcService<Restaurant.API.GrpcServices.PaidSessionClosureGrpcService>();
app.MapGrpcService<Restaurant.API.GrpcServices.ReservationGrpcService>();
app.MapGrpcService<Restaurant.API.GrpcServices.RestaurantStaffGrpcService>();
app.MapGrpcService<Restaurant.API.GrpcServices.RestaurantAccessGrpcService>();
app.MapGrpcService<Restaurant.API.GrpcServices.BillingSessionGrpcService>();
app.MapGrpcService<Restaurant.API.GrpcServices.GuestAccessGrpcService>();
app.MapGrpcService<Restaurant.API.GrpcServices.ServiceRequestGrpcService>();

app.MapGet("/health/live", () =>
{
    return Results.Ok();
});

app.MapGet("/health/ready", async (RestaurantDbContext db, CancellationToken cancellationToken) =>
{
    var canConnect = await db.Database.CanConnectAsync(cancellationToken);
    return canConnect ? Results.Ok() : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
});

app.Run();
