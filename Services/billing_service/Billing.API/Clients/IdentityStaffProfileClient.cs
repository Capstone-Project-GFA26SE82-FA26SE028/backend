using Backend.Contracts.Identity;
using Billing.BLL.Interfaces;
using Grpc.Core;

namespace Billing.API.Clients;

public sealed class IdentityStaffProfileClient(
    UserGrpc.UserGrpcClient client,
    IConfiguration configuration) : IBillingStaffProfileClient
{
    public async Task<IReadOnlyDictionary<Guid, string>> GetDisplayNamesAsync(
        Guid restaurantId,
        IReadOnlyCollection<Guid> userIds,
        CancellationToken ct)
    {
        var displayNames = new Dictionary<Guid, string>();
        if (restaurantId == Guid.Empty || userIds.Count == 0)
        {
            return displayNames;
        }

        var key = configuration["StaffProvisioning:ServiceKey"];
        if (string.IsNullOrEmpty(key) || key.Length < 32)
        {
            return displayNames;
        }

        var metadata = new Metadata
        {
            { "x-staff-provisioning-key", key }
        };

        foreach (var batch in userIds.Where(id => id != Guid.Empty).Distinct().Chunk(100))
        {
            try
            {
                var request = new StaffProfilesRequest
                {
                    RestaurantId = restaurantId.ToString()
                };
                request.UserIds.AddRange(batch.Select(id => id.ToString()));
                var reply = await client.GetStaffProfilesAsync(
                    request,
                    metadata,
                    DateTime.UtcNow.AddSeconds(5),
                    ct);
                if (!reply.IsSuccess)
                {
                    continue;
                }

                foreach (var profile in reply.Items)
                {
                    var name = string.IsNullOrWhiteSpace(profile.FullName)
                        ? profile.UserName
                        : profile.FullName;
                    if (Guid.TryParse(profile.UserId, out var userId) && !string.IsNullOrWhiteSpace(name))
                    {
                        displayNames[userId] = name.Trim();
                    }
                }
            }
            catch (RpcException) when (!ct.IsCancellationRequested)
            {
                // Staff profile enrichment is best-effort; fallback to ID on the caller side.
            }
        }

        return displayNames;
    }
}
