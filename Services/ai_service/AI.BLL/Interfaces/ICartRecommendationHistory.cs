namespace AI.BLL.Interfaces;

public interface ICartRecommendationHistory
{
    IReadOnlyList<Guid> GetRecentlySuggested(Guid restaurantId, Guid cartId, string cartVersion);

    void RecordSuggested(Guid restaurantId, Guid cartId, string cartVersion, IEnumerable<Guid> itemIds, bool resetCycle);
}
