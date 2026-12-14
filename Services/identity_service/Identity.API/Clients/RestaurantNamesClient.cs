using Backend.Contracts.Restaurant;
using Identity.BLL.Interfaces;

namespace Identity.API.Clients;

public sealed class RestaurantNamesClient(RestaurantGrpc.RestaurantGrpcClient client) : IRestaurantNames
{
    public async Task<IReadOnlyDictionary<Guid, string>> GetAsync(Guid[] ids, CancellationToken ct)
    {
        var summaries = await GetSummariesAsync(ids, ct);
        return summaries.ToDictionary(item => item.Key, item => item.Value.Name);
    }

    public async Task<IReadOnlyDictionary<Guid, RestaurantSummary>> GetSummariesAsync(Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, RestaurantSummary>();
        }

        var request = new RestaurantNamesRequest();
        request.RestaurantIds.AddRange(ids.Select(id => id.ToString()));
        var reply = await client.GetNamesAsync(request, deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: ct);
        return reply.Names.ToDictionary(
            item => Guid.Parse(item.Key),
            item => new RestaurantSummary(
                item.Value,
                reply.LogoUrls.TryGetValue(item.Key, out var logoUrl) && !string.IsNullOrWhiteSpace(logoUrl) ? logoUrl : null));
    }
}
