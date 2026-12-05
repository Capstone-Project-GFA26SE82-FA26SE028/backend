using Customer.API.GrpcServices;
using Customer.BLL.Extensions;
using Customer.DAL.Extensions;
using Customer.DAL.Models;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHttpContextAccessor();
builder.Services.AddGrpc(options =>
{
    options.Interceptors.Add<RestaurantIsolation.RestaurantScopeInterceptor>();
});
builder.Services.AddGrpcClient<Backend.Contracts.Restaurant.RestaurantAccessGrpc.RestaurantAccessGrpcClient>(options =>
{
    options.Address = new Uri(builder.Configuration["GrpcServices:Restaurant"]!);
});

builder.Services.AddScoped<Customer.BLL.Interfaces.IGuestCustomerScopeClient, Customer.API.Clients.GuestCustomerScopeClient>();
builder.Services.AddGrpcClient<Backend.Contracts.Restaurant.GuestAccessGrpc.GuestAccessGrpcClient>(options =>
{
    options.Address = new Uri(builder.Configuration["GrpcServices:Restaurant"]!);
});

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("Vui lòng cấu hình ConnectionStrings:DefaultConnection trong appsettings.json hoặc biến môi trường.");
}

builder.Services.AddCustomerPersistence(connectionString);
builder.Services.AddCustomerBusinessServices();
builder.Services.AddScoped<Customer.BLL.Interfaces.ILoyaltyManagerAccess, Customer.API.Clients.LoyaltyManagerAccess>();

var app = builder.Build();

app.MapGrpcService<CustomerGrpcService>();
app.MapGrpcService<FeedbackGrpcService>();

app.MapGet("/health/live", () =>
{
    return Results.Ok();
});

app.MapGet("/health/ready", async (CustomerDbContext db, CancellationToken cancellationToken) =>
{
    var canConnect = await db.Database.CanConnectAsync(cancellationToken);
    return canConnect ? Results.Ok() : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
});

app.Run();
