using Ordering.Common.DTOs;

namespace Ordering.BLL.Interfaces;

public interface IOrderService
{
    Task<(OrderDTO Order, bool Created)> Create(Guid sessionId, string key, CreateOrderDTO request, string guestToken, CancellationToken ct);

    Task<OrderDTO> GetById(Guid sessionId, Guid id, string guestToken, CancellationToken ct);

    Task<List<OrderDTO>> GetAll(Guid sessionId, int page, int pageSize, string guestToken, CancellationToken ct);

    Task<OrderDTO> Confirm(Guid sessionId, Guid id, string version, CancellationToken ct);

    Task<(OrderDTO Order, bool Created)> CreateTakeaway(Guid restaurantId, string key, SubmitTakeawayDTO request, CancellationToken ct);

    Task<(List<OrderDTO> Items, int TotalCount)> GetMyTakeawayOrders(string? status, int page, int pageSize, CancellationToken ct);

    Task<OrderDTO> GetTakeawayById(Guid restaurantId, Guid id, CancellationToken ct);

    Task<List<OrderDTO>> GetAllTakeaway(Guid restaurantId, string? status, int page, int pageSize, CancellationToken ct);

    Task<OrderDTO> CollectTakeaway(Guid restaurantId, Guid id, string version, string pickupCode, bool handoverConfirmed, CancellationToken ct);

    Task<OrderDTO> CancelTakeaway(Guid restaurantId, Guid id, string version, CancellationToken ct, string? reason = null);

    Task<OrderDTO> AcceptTakeaway(Guid restaurantId, Guid id, string version, CancellationToken ct);

    Task<OrderDTO> RejectTakeaway(Guid restaurantId, Guid id, string version, string reason, CancellationToken ct);

    Task ReconcileTakeaway(CancellationToken ct);

    Task<IReadOnlyList<TakeawayRealtimeUpdateDTO>> ReconcileTakeawayWithUpdates(CancellationToken ct);

    Task<IReadOnlyList<TakeawayRealtimeUpdateDTO>> ReconcileTakeawayDeliveries(CancellationToken ct, DateTime? staleBefore = null);

    Task<RefundAccountDTO> GetRefundAccount(Guid restaurantId, Guid id, CancellationToken ct);
    Task<RefundAccountDTO> SaveRefundAccount(Guid restaurantId, Guid id, RefundAccountDTO request, CancellationToken ct);
    Task<OrderDTO> VerifyTakeawayRefund(Guid restaurantId, Guid id, byte[] receiptImage, string? reference, CancellationToken ct);

    Task<TakeawayDeliveryQuoteDTO> QuoteTakeawayDelivery(Guid restaurantId, TakeawayDeliveryQuoteRequestDTO request, CancellationToken ct);

    Task<OrderDTO> DispatchTakeawayDelivery(Guid restaurantId, Guid id, string version, CancellationToken ct);

    Task<OrderDTO> SyncTakeawayDelivery(Guid restaurantId, Guid id, CancellationToken ct);

    Task<OrderDTO> CancelTakeawayDelivery(Guid restaurantId, Guid id, string version, CancellationToken ct);

    Task<LalamoveWebhookResultDTO> ProcessLalamoveWebhook(string rawBody, string requestPath, CancellationToken ct);

    Task<OrderDTO> ServeItem(Guid sessionId, Guid id, Guid orderItemId, string? version, CancellationToken ct);

    Task<PopularItemsResultDTO> GetPopularItems(Guid sessionId, string guestToken, Guid? scopedRestaurantId, Guid? customerRef, int limit, int days, CancellationToken ct)
    {
        return Task.FromResult(new PopularItemsResultDTO(Guid.Empty, [], [], false, null));
    }
}
