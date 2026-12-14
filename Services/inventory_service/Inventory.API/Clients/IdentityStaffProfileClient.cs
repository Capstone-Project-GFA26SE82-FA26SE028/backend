using Backend.Contracts.Identity;
using Grpc.Core;
using Inventory.BLL.Interfaces;

namespace Inventory.API.Clients;

public sealed class IdentityStaffProfileClient(UserGrpc.UserGrpcClient client, IConfiguration configuration)
    : IInventoryStaffProfileClient
{
    public async Task<string?> GetFullNameAsync(Guid restaurantId, Guid userId, CancellationToken ct)
    {
        if (userId == Guid.Empty)
        {
            return null;
        }

        var profiles = await GetProfilesAsync(restaurantId, [userId], ct);
        var profile = profiles.FirstOrDefault(item => Guid.TryParse(item.UserId, out var id) && id == userId);
        return string.IsNullOrWhiteSpace(profile?.FullName) ? null : profile.FullName.Trim();
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetDisplayNamesAsync(Guid restaurantId,
        IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var profiles = await GetProfilesAsync(restaurantId, userIds, ct);
        var displayNames = new Dictionary<Guid, string>();
        foreach (var profile in profiles)
        {
            var name = string.IsNullOrWhiteSpace(profile.FullName) ? profile.UserName : profile.FullName;
            if (Guid.TryParse(profile.UserId, out var userId) && !string.IsNullOrWhiteSpace(name))
            {
                displayNames[userId] = name.Trim();
            }
        }

        return displayNames;
    }

    private async Task<IReadOnlyList<UserInfo>> GetProfilesAsync(Guid restaurantId,
        IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        if (restaurantId == Guid.Empty || userIds.Count == 0)
        {
            return [];
        }

        var key = configuration["StaffProvisioning:ServiceKey"];
        if (string.IsNullOrEmpty(key) || key.Length < 32)
        {
            return [];
        }

        try
        {
            var request = new StaffProfilesRequest
            {
                RestaurantId = restaurantId.ToString()
            };
            request.UserIds.AddRange(userIds.Select(id => id.ToString()));
            var reply = await client.GetStaffProfilesAsync(
                request,
                new Metadata
                {
                    { "x-staff-provisioning-key", key }
                },
                DateTime.UtcNow.AddSeconds(5),
                ct);
            return reply.IsSuccess ? reply.Items : [];
        }
        catch (RpcException) when (!ct.IsCancellationRequested)
        {
            return [];
        }
    }
}
