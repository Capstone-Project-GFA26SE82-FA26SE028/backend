using System.Collections.Concurrent;
using AI.BLL.Interfaces;

namespace AI.BLL.Implements;

public sealed class CartRecommendationHistory(TimeProvider clock) : ICartRecommendationHistory
{
    private const int MaxEntries = 2000;
    private const int MaxStoredItemsPerCart = 200;
    private static readonly TimeSpan EntryTtl = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<(Guid RestaurantId, Guid CartId), Entry> entries = new();

    public IReadOnlyList<Guid> GetRecentlySuggested(Guid restaurantId, Guid cartId, string cartVersion)
    {
        if (restaurantId == Guid.Empty || cartId == Guid.Empty || string.IsNullOrEmpty(cartVersion))
        {
            return [];
        }

        var key = (restaurantId, cartId);
        if (!entries.TryGetValue(key, out var entry))
        {
            return [];
        }

        if (entry.ExpiresAt <= clock.GetUtcNow() || !string.Equals(entry.CartVersion, cartVersion, StringComparison.Ordinal))
        {
            entries.TryRemove(key, out _);
            return [];
        }

        return entry.ItemIds;
    }

    public void RecordSuggested(Guid restaurantId, Guid cartId, string cartVersion, IEnumerable<Guid> itemIds, bool resetCycle)
    {
        if (restaurantId == Guid.Empty || cartId == Guid.Empty || string.IsNullOrEmpty(cartVersion))
        {
            return;
        }

        var incoming = itemIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();
        if (incoming.Length == 0)
        {
            return;
        }

        var now = clock.GetUtcNow();
        if (entries.Count >= MaxEntries)
        {
            PruneExpired(now);
        }

        var key = (restaurantId, cartId);
        entries.AddOrUpdate(
            key,
            _ => new Entry(cartVersion, incoming, now.Add(EntryTtl)),
            (_, existing) =>
            {
                if (resetCycle
                    || existing.ExpiresAt <= now
                    || !string.Equals(existing.CartVersion, cartVersion, StringComparison.Ordinal))
                {
                    return new Entry(cartVersion, incoming, now.Add(EntryTtl));
                }

                var combined = existing.ItemIds
                    .Concat(incoming)
                    .Distinct()
                    .TakeLast(MaxStoredItemsPerCart)
                    .ToArray();
                return new Entry(cartVersion, combined, now.Add(EntryTtl));
            });
    }

    private void PruneExpired(DateTimeOffset now)
    {
        foreach (var pair in entries)
        {
            if (pair.Value.ExpiresAt <= now)
            {
                entries.TryRemove(pair.Key, out _);
            }
        }

        if (entries.Count < MaxEntries)
        {
            return;
        }

        var oldest = entries
            .OrderBy(pair => pair.Value.ExpiresAt)
            .Take(entries.Count - MaxEntries + 1)
            .Select(pair => pair.Key)
            .ToArray();
        foreach (var key in oldest)
        {
            entries.TryRemove(key, out _);
        }
    }

    private sealed record Entry(string CartVersion, IReadOnlyList<Guid> ItemIds, DateTimeOffset ExpiresAt);
}
