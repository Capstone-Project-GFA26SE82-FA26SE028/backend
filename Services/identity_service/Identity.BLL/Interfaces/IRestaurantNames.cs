namespace Identity.BLL.Interfaces;

public sealed record RestaurantSummary(string Name, string? LogoUrl);

public interface IRestaurantNames
{
    Task<IReadOnlyDictionary<Guid, string>> GetAsync(Guid[] ids, CancellationToken ct);

    async Task<IReadOnlyDictionary<Guid, RestaurantSummary>> GetSummariesAsync(Guid[] ids, CancellationToken ct)
    {
        var names = await GetAsync(ids, ct);
        return names.ToDictionary(item => item.Key, item => new RestaurantSummary(item.Value, null));
    }
}
