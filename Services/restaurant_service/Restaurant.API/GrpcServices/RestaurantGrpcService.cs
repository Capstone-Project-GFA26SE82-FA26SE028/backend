using Backend.Contracts.Restaurant;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Restaurant.API.Management;
using Restaurant.BLL.Interfaces;
using Restaurant.Common.DTOs;

namespace Restaurant.API.GrpcServices;

public sealed class RestaurantGrpcService(IRestaurantService service) : RestaurantGrpc.RestaurantGrpcBase
{
    public override async Task<RestaurantLogoUploadReply> UploadLogo(RestaurantLogoUploadRequest request, ServerCallContext context)
    {
        return new RestaurantLogoUploadReply
        {
            LogoUrl = await service.UploadLogo(ManagementMapping.Id(request.RestaurantId), request.Image.ToByteArray(),
                context.CancellationToken)
        };
    }

    public override async Task<RestaurantNamesReply> GetNames(RestaurantNamesRequest request, ServerCallContext context)
    {
        var summaries = await service.GetSummaries(request.RestaurantIds.Select(ManagementMapping.Id).ToArray(), context.CancellationToken);
        var reply = new RestaurantNamesReply();
        foreach (var item in summaries)
        {
            var key = item.Key.ToString();
            reply.Names.Add(key, item.Value.Name);
            if (!string.IsNullOrWhiteSpace(item.Value.LogoUrl))
            {
                reply.LogoUrls.Add(key, item.Value.LogoUrl);
            }
        }

        return reply;
    }

    public override async Task<RestaurantPage> Browse(ListRequest request, ServerCallContext context)
    {
        var page = await service.Browse(ManagementMapping.ToDto(request), context.CancellationToken);
        var reply = new RestaurantPage
        {
            TotalCount = page.TotalCount,
            Page = page.Page,
            PageSize = page.PageSize
        };
        reply.Items.AddRange(page.Items.Select(ManagementMapping.ToWire));
        return reply;
    }

    public override async Task<RestaurantPage> GetAll(ListRequest request, ServerCallContext context)
    {
        var page = await service.GetAll(ManagementMapping.ToDto(request), context.CancellationToken);
        var reply = new RestaurantPage
        {
            TotalCount = page.TotalCount,
            Page = page.Page,
            PageSize = page.PageSize
        };
        reply.Items.AddRange(page.Items.Select(ManagementMapping.ToWire));
        return reply;
    }

    public override async Task<RestaurantInfo> GetById(IdRequest request, ServerCallContext context)
    {
        return ManagementMapping.ToWire(await service.GetById(ManagementMapping.Id(request.Id), context.CancellationToken));
    }

    public override async Task<RestaurantLocationReply> GetLocation(IdRequest request, ServerCallContext context)
    {
        var restaurant = await service.GetLocation(ManagementMapping.Id(request.Id), context.CancellationToken);
        var info = ManagementMapping.ToWire(restaurant);
        var reply = new RestaurantLocationReply
        {
            RestaurantId = restaurant.RestaurantId.ToString(),
            RestaurantName = restaurant.RestaurantName ?? "",
            Address = restaurant.Address ?? "",
            Hotline = restaurant.Hotline ?? "",
            TimeZone = info.TimeZone
        };
        reply.OpeningHours.AddRange(info.OpeningHours);
        if (restaurant.Latitude.HasValue)
        {
            reply.Latitude = restaurant.Latitude.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (restaurant.Longitude.HasValue)
        {
            reply.Longitude = restaurant.Longitude.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return reply;
    }

    public override async Task<RestaurantInfo> Create(RestaurantInfo request, ServerCallContext context)
    {
        return ManagementMapping.ToWire(await service.Create(ManagementMapping.ToDto(request), context.CancellationToken));
    }

    public override async Task<RestaurantInfo> Update(RestaurantInfo request, ServerCallContext context)
    {
        return ManagementMapping.ToWire(await service.Update(ManagementMapping.Id(request.RestaurantId),
            ManagementMapping.ToDto(request), context.CancellationToken));
    }
}
