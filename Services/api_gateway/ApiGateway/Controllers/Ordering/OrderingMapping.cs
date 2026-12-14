using System.Globalization;
using ApiGateway.DTOs.Ordering;
using Backend.Contracts.Ordering;

namespace ApiGateway.Controllers.Ordering;

internal static class OrderingMapping
{
    public static OptionSelectionDTO Map(OptionSelectionInfo value)
    {
        return new OptionSelectionDTO
        {
            OptionId = Guid.Parse(value.OptionId),
            Quantity = value.Quantity
        };
    }

    public static SelectionDTO Map(SelectionInfo value)
    {
        return new SelectionDTO
        {
            ItemId = Guid.Parse(value.ItemId),
            Quantity = value.Quantity,
            Note = value.HasNote ? value.Note : null,
            Options = value.Options.Select(Map).ToList()
        };
    }

    public static QuotedOptionDTO Map(QuotedOptionInfo value)
    {
        return new QuotedOptionDTO
        {
            OptionId = Guid.Parse(value.OptionId),
            Name = value.Name,
            Quantity = value.Quantity,
            ExtraPrice = decimal.Parse(value.ExtraPrice, CultureInfo.InvariantCulture)
        };
    }

    public static QuotedItemDTO Map(QuotedItemInfo value)
    {
        return new QuotedItemDTO
        {
            ItemId = Guid.Parse(value.ItemId),
            Name = value.Name,
            ImageUrl = value.HasImageUrl ? value.ImageUrl : null,
            RecipeVersionId = Guid.Parse(value.RecipeVersionId),
            KitchenStationId = value.HasKitchenStationId ? Guid.Parse(value.KitchenStationId) : null,
            Quantity = value.Quantity,
            UnitPrice = decimal.Parse(value.UnitPrice, CultureInfo.InvariantCulture),
            Options = value.Options.Select(Map).ToList()
        };
    }

    public static QuoteErrorDTO Map(QuoteErrorInfo value)
    {
        return new QuoteErrorDTO
        {
            LineIndex = value.LineIndex,
            Code = value.Code,
            Message = value.Message
        };
    }

    public static QuoteDTO Map(QuoteInfo value)
    {
        return new QuoteDTO
        {
            IsValid = value.IsValid,
            Message = value.Message,
            EvaluatedAt = DateTimeOffset.Parse(value.EvaluatedAt, CultureInfo.InvariantCulture),
            TotalAmount = value.HasTotalAmount ? decimal.Parse(value.TotalAmount, CultureInfo.InvariantCulture) : null,
            Items = value.Items.Select(Map).ToList(),
            Errors = value.Errors.Select(Map).ToList()
        };
    }

    public static CartDTO Map(CartInfo value)
    {
        return new CartDTO
        {
            RestaurantId = string.IsNullOrEmpty(value.RestaurantId) ? null : Guid.Parse(value.RestaurantId),
            CartId = Guid.Parse(value.CartId),
            TableSessionId = string.IsNullOrEmpty(value.TableSessionId) ? null : (Guid?)Guid.Parse(value.TableSessionId),
            ExpiresAt = DateTimeOffset.Parse(value.ExpiresAt, CultureInfo.InvariantCulture),
            Version = value.Version,
            Items = value.Items.Select(Map).ToList(),
            Quote = value.Quote is null ? null : Map(value.Quote)
        };
    }

    public static OrderLineDTO Map(OrderLineInfo value)
    {
        return MapOrderLine<OrderLineDTO>(value);
    }

    public static T MapOrderLine<T>(OrderLineInfo value) where T : OrderLineDTO, new()
    {
        return new T
        {
            OrderItemId = Guid.Parse(value.OrderItemId),
            ItemId = Guid.Parse(value.ItemId),
            RecipeVersionId = value.HasRecipeVersionId ? Guid.Parse(value.RecipeVersionId) : null,
            NameSnapshot = value.NameSnapshot,
            Quantity = value.Quantity,
            CancelledQuantity = value.CancelledQuantity,
            RemainingQuantity = value.RemainingQuantity,
            UnitPriceSnapshot = decimal.Parse(value.UnitPriceSnapshot, CultureInfo.InvariantCulture),
            LineTotal = decimal.Parse(value.LineTotal, CultureInfo.InvariantCulture),
            Note = value.HasNote ? value.Note : null,
            Status = value.Status,
            Options = value.Options.Select(Map).ToList()
        };
    }

    public static OrderDTO Map(OrderInfo value)
    {
        return new OrderDTO
        {
            OrderId = Guid.Parse(value.OrderId),
            OrderNumber = value.OrderNumber,
            PickupName = string.IsNullOrEmpty(value.PickupName) ? null : value.PickupName,
            PickupPhone = string.IsNullOrEmpty(value.PickupPhone) ? null : value.PickupPhone,
            PickupCode = string.IsNullOrEmpty(value.PickupCode) ? null : value.PickupCode,
            PaymentStatus = string.IsNullOrEmpty(value.PaymentStatus) ? null : value.PaymentStatus,
            CheckoutUrl = string.IsNullOrEmpty(value.CheckoutUrl) ? null : value.CheckoutUrl,
            CancellationReason = string.IsNullOrEmpty(value.CancellationReason) ? null : value.CancellationReason,
            RefundReference = string.IsNullOrEmpty(value.RefundReference) ? null : value.RefundReference,
            RefundEvidence = string.IsNullOrEmpty(value.RefundEvidence) ? null : value.RefundEvidence,
            ReadyForPickupAt = string.IsNullOrEmpty(value.ReadyForPickupAt) ? null : DateTimeOffset.Parse(value.ReadyForPickupAt, CultureInfo.InvariantCulture),
            RefundedAt = string.IsNullOrEmpty(value.RefundedAt) ? null : DateTimeOffset.Parse(value.RefundedAt, CultureInfo.InvariantCulture),
            CancellationRequested = value.CancellationRequested,
            RestaurantId = string.IsNullOrEmpty(value.RestaurantId) ? null : Guid.Parse(value.RestaurantId),
            TableSessionId = string.IsNullOrEmpty(value.TableSessionId) ? null : Guid.Parse(value.TableSessionId),
            Channel = value.HasChannel ? value.Channel : "DineIn",
            Source = value.Source,
            Status = value.Status,
            Version = value.Version,
            CreatedBy = value.HasCreatedBy ? Guid.Parse(value.CreatedBy) : null,
            CreatedAt = DateTimeOffset.Parse(value.CreatedAt, CultureInfo.InvariantCulture),
            ConfirmedBy = value.HasConfirmedBy ? Guid.Parse(value.ConfirmedBy) : null,
            ConfirmedAt = value.HasConfirmedAt ? DateTimeOffset.Parse(value.ConfirmedAt, CultureInfo.InvariantCulture) : null,
            TotalAmount = decimal.Parse(value.TotalAmount, CultureInfo.InvariantCulture),
            FulfillmentType = string.IsNullOrEmpty(value.FulfillmentType) ? "Pickup" : value.FulfillmentType,
            DeliveryAddress = value.HasDeliveryAddress ? value.DeliveryAddress : null,
            DeliveryLatitude = value.HasDeliveryLatitude && decimal.TryParse(value.DeliveryLatitude, NumberStyles.Any, CultureInfo.InvariantCulture, out var dLat) ? dLat : null,
            DeliveryLongitude = value.HasDeliveryLongitude && decimal.TryParse(value.DeliveryLongitude, NumberStyles.Any, CultureInfo.InvariantCulture, out var dLng) ? dLng : null,
            DeliveryNote = value.HasDeliveryNote ? value.DeliveryNote : null,
            DeliveryFee = string.IsNullOrEmpty(value.DeliveryFee) ? 0m : decimal.Parse(value.DeliveryFee, CultureInfo.InvariantCulture),
            Delivery = value.Delivery is null ? null : MapDelivery(value.Delivery),
            Items = value.Items.Select(Map).ToList()
        };
    }

    public static OrderDeliveryDTO MapDelivery(OrderDeliveryInfo value)
    {
        return new OrderDeliveryDTO
        {
            Provider = value.Provider,
            QuotationId = value.HasQuotationId ? value.QuotationId : null,
            ExternalOrderId = value.HasExternalOrderId ? value.ExternalOrderId : null,
            ServiceType = value.ServiceType,
            Status = value.Status,
            FeeAmount = string.IsNullOrEmpty(value.FeeAmount) ? 0m : decimal.Parse(value.FeeAmount, CultureInfo.InvariantCulture),
            Currency = value.Currency,
            ShareLink = value.HasShareLink ? value.ShareLink : null,
            DriverId = value.HasDriverId ? value.DriverId : null,
            DriverName = value.HasDriverName ? value.DriverName : null,
            DriverPhone = value.HasDriverPhone ? value.DriverPhone : null,
            DriverPlate = value.HasDriverPlate ? value.DriverPlate : null,
            LastError = value.HasLastError ? value.LastError : null,
            UpdatedAt = value.HasUpdatedAt && DateTimeOffset.TryParse(value.UpdatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var updatedAt) ? updatedAt : null
        };
    }

    public static SelectionInfo WriteSelection(SelectionDTO value)
    {
        var result = new SelectionInfo
        {
            ItemId = value.ItemId.ToString(),
            Quantity = value.Quantity
        };
        if (value.Note is not null)
        {
            result.Note = value.Note;
        }

        result.Options.AddRange(value.Options.Select(option => new OptionSelectionInfo
        {
            OptionId = option.OptionId.ToString(),
            Quantity = option.Quantity
        }));
        return result;
    }

    public static object Map(KitchenTaskInfo value, IReadOnlyDictionary<string, string>? tableCodes = null)
    {
        var taskId = Guid.Parse(value.KitchenTaskId);
        return new
        {
            value.Channel,
            KitchenTaskId = taskId,
            TaskCode = $"KT-{ShortSuffix(taskId)}",
            KitchenStationId = Guid.Parse(value.KitchenStationId),
            value.KitchenStationCode,
            value.KitchenStationName,
            OrderItemId = Guid.Parse(value.OrderItemId),
            OrderId = Guid.Parse(value.OrderId),
            OrderNumber = ShortOrderNumber(value.OrderNumber),
            TableCode = tableCodes?.GetValueOrDefault(value.OriginalTableId),
            TableSessionId = string.IsNullOrEmpty(value.TableSessionId) ? null : (Guid?)Guid.Parse(value.TableSessionId),
            OriginalTableId = value.HasOriginalTableId ? Guid.Parse(value.OriginalTableId) : (Guid?)null,
            ItemId = Guid.Parse(value.ItemId),
            value.NameSnapshot,
            value.Quantity,
            Note = value.HasNote ? value.Note : null,
            value.Status,
            value.Priority,
            QueuedAt = DateTimeOffset.Parse(value.QueuedAt, CultureInfo.InvariantCulture),
            CookingAt = value.HasCookingAt ? DateTimeOffset.Parse(value.CookingAt, CultureInfo.InvariantCulture) : (DateTimeOffset?)null,
            ReadyAt = value.HasReadyAt ? DateTimeOffset.Parse(value.ReadyAt, CultureInfo.InvariantCulture) : (DateTimeOffset?)null,
            EstimatedMinutes = value.HasEstimatedMinutes ? value.EstimatedMinutes : (int?)null,
            DueAt = value.HasDueAt ? DateTimeOffset.Parse(value.DueAt, CultureInfo.InvariantCulture) : (DateTimeOffset?)null,
            value.IsLate,
            value.Version,
            Options = value.Options.Select(o => new
            {
                OptionId = Guid.Parse(o.OptionId),
                o.Name,
                o.Quantity
            }).ToList()
        };
    }

    private static string ShortOrderNumber(string number)
    {
        var separator = number.IndexOf('-');
        if (separator < 0 || number[..separator] is not ("ORD" or "TR")
            || !Guid.TryParseExact(number[(separator + 1)..], "N", out var code))
        {
            return number;
        }

        return $"{number[..separator]}-{ShortSuffix(code)}";
    }

    private static string ShortSuffix(Guid id)
    {
        return id.ToString("N")[^12..].ToUpperInvariant();
    }

    public static object Map(KitchenSummaryReply value)
    {
        return new
        {
            value.PendingCount,
            value.CookingCount,
            value.ReadyCount,
            value.AvgCookingTimeMinutes
        };
    }

    public static object Map(KitchenBatchGroupInfo value)
    {
        return new
        {
            ItemId = Guid.Parse(value.ItemId),
            value.ItemName,
            KitchenStationId = Guid.Parse(value.KitchenStationId),
            value.KitchenStationName,
            value.TotalQuantity,
            Tasks = value.Tasks.Select(t => new
            {
                KitchenTaskId = Guid.Parse(t.KitchenTaskId),
                OrderId = Guid.Parse(t.OrderId),
                t.OrderNumber,
                t.TableCode,
                t.Quantity,
                Note = t.HasNote ? t.Note : null,
                t.Priority,
                EstimatedMinutes = t.HasEstimatedMinutes ? t.EstimatedMinutes : (int?)null,
                QueuedAt = DateTimeOffset.Parse(t.QueuedAt, CultureInfo.InvariantCulture)
            }).ToList()
        };
    }

    public static object Map(KitchenBatchActionReply value)
    {
        return new
        {
            value.AffectedCount,
            value.Status
        };
    }

    public static object Map(FireCourseReply value)
    {
        return new
        {
            value.ActivatedCount,
            value.Message
        };
    }
}
