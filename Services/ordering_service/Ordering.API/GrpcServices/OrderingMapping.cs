using System.Globalization;
using Backend.Contracts.Ordering;
using Ordering.Common.DTOs;

namespace Ordering.API.GrpcServices;

internal static class OrderingMapping
{
    public static OptionSelectionInfo Map(OptionSelectionDTO value)
    {
        var result = new OptionSelectionInfo
        {
            OptionId = value.OptionId.ToString(),
            Quantity = value.Quantity
        };
        return result;
    }

    public static SelectionInfo Map(SelectionDTO value)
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

        result.Options.AddRange(value.Options.Select(Map));
        return result;
    }

    public static QuotedOptionInfo Map(QuotedOptionDTO value)
    {
        var result = new QuotedOptionInfo
        {
            OptionId = value.OptionId.ToString(),
            Name = value.Name,
            Quantity = value.Quantity,
            ExtraPrice = value.ExtraPrice.ToString(CultureInfo.InvariantCulture)
        };
        return result;
    }

    public static QuotedItemInfo Map(QuotedItemDTO value)
    {
        var result = new QuotedItemInfo
        {
            ItemId = value.ItemId.ToString(),
            Name = value.Name,
            RecipeVersionId = value.RecipeVersionId.ToString(),
            Quantity = value.Quantity,
            UnitPrice = value.UnitPrice.ToString(CultureInfo.InvariantCulture)
        };
        result.Options.AddRange(value.Options.Select(Map));
        if (value.ImageUrl is not null)
        {
            result.ImageUrl = value.ImageUrl;
        }

        if (value.KitchenStationId.HasValue)
        {
            result.KitchenStationId = value.KitchenStationId.Value.ToString();
        }

        if (value.PreparationTimeMinutes.HasValue && value.PreparationTimeMinutes.Value > 0)
        {
            result.PreparationTimeMinutes = value.PreparationTimeMinutes.Value;
        }

        return result;
    }

    public static QuoteErrorInfo Map(QuoteErrorDTO value)
    {
        var result = new QuoteErrorInfo
        {
            LineIndex = value.LineIndex,
            Code = value.Code,
            Message = value.Message
        };
        return result;
    }

    public static QuoteInfo Map(QuoteDTO value)
    {
        var result = new QuoteInfo
        {
            IsValid = value.IsValid,
            Message = value.Message,
            EvaluatedAt = value.EvaluatedAt.ToString("O", CultureInfo.InvariantCulture)
        };
        if (value.TotalAmount.HasValue)
        {
            result.TotalAmount = value.TotalAmount.Value.ToString(CultureInfo.InvariantCulture);
        }

        result.Items.AddRange(value.Items.Select(Map));
        result.Errors.AddRange(value.Errors.Select(Map));
        return result;
    }

    public static CartInfo Map(CartDTO value)
    {
        var result = new CartInfo
        {
            RestaurantId = value.RestaurantId?.ToString() ?? string.Empty,
            CartId = value.CartId.ToString(),
            TableSessionId = value.TableSessionId.ToString() ?? string.Empty,
            ExpiresAt = value.ExpiresAt.ToString("O", CultureInfo.InvariantCulture),
            Version = value.Version
        };
        result.Items.AddRange(value.Items.Select(Map));
        result.Quote = value.Quote is null ? null : Map(value.Quote);
        return result;
    }

    public static OrderLineInfo Map(OrderLineDTO value)
    {
        var result = new OrderLineInfo
        {
            OrderItemId = value.OrderItemId.ToString(),
            ItemId = value.ItemId.ToString(),
            NameSnapshot = value.NameSnapshot,
            Quantity = value.Quantity,
            CancelledQuantity = value.CancelledQuantity,
            RemainingQuantity = value.RemainingQuantity,
            UnitPriceSnapshot = value.UnitPriceSnapshot.ToString(CultureInfo.InvariantCulture),
            LineTotal = value.LineTotal.ToString(CultureInfo.InvariantCulture),
            Status = value.Status
        };
        if (value.RecipeVersionId.HasValue)
        {
            result.RecipeVersionId = value.RecipeVersionId.Value.ToString();
        }

        if (value.Note is not null)
        {
            result.Note = value.Note;
        }

        result.Options.AddRange(value.Options.Select(Map));
        return result;
    }

    public static OrderInfo Map(OrderDTO value)
    {
        var result = new OrderInfo
        {
            OrderId = value.OrderId.ToString(),
            OrderNumber = value.OrderNumber,
            PickupName = value.PickupName ?? string.Empty,
            PickupPhone = value.PickupPhone ?? string.Empty,
            PickupCode = value.PickupCode ?? string.Empty,
            PaymentStatus = value.PaymentStatus ?? string.Empty,
            CheckoutUrl = value.CheckoutUrl ?? string.Empty,
            CancellationReason = value.CancellationReason ?? string.Empty,
            RefundReference = value.RefundReference ?? string.Empty,
            RefundEvidence = value.RefundEvidence ?? string.Empty,
            ReadyForPickupAt = value.ReadyForPickupAt?.ToString("O") ?? string.Empty,
            RefundedAt = value.RefundedAt?.ToString("O") ?? string.Empty,
            CancellationRequested = value.CancellationRequested,
            RestaurantId = value.RestaurantId?.ToString() ?? string.Empty,
            TableSessionId = value.TableSessionId.ToString() ?? string.Empty,
            Source = value.Source,
            Status = value.Status,
            Version = value.Version,
            CreatedAt = value.CreatedAt.ToString("O", CultureInfo.InvariantCulture),
            TotalAmount = value.TotalAmount.ToString(CultureInfo.InvariantCulture),
            Channel = value.Channel,
            FulfillmentType = string.IsNullOrEmpty(value.FulfillmentType) ? "Pickup" : value.FulfillmentType,
            DeliveryFee = value.DeliveryFee.ToString(CultureInfo.InvariantCulture)
        };
        if (value.DeliveryAddress is not null)
        {
            result.DeliveryAddress = value.DeliveryAddress;
        }

        if (value.DeliveryLatitude.HasValue)
        {
            result.DeliveryLatitude = value.DeliveryLatitude.Value.ToString(CultureInfo.InvariantCulture);
        }

        if (value.DeliveryLongitude.HasValue)
        {
            result.DeliveryLongitude = value.DeliveryLongitude.Value.ToString(CultureInfo.InvariantCulture);
        }

        if (value.DeliveryNote is not null)
        {
            result.DeliveryNote = value.DeliveryNote;
        }

        if (value.Delivery is not null)
        {
            result.Delivery = MapDelivery(value.Delivery);
        }

        if (value.CreatedBy.HasValue)
        {
            result.CreatedBy = value.CreatedBy.Value.ToString();
        }

        if (value.ConfirmedBy.HasValue)
        {
            result.ConfirmedBy = value.ConfirmedBy.Value.ToString();
        }

        if (value.ConfirmedAt.HasValue)
        {
            result.ConfirmedAt = value.ConfirmedAt.Value.ToString("O", CultureInfo.InvariantCulture);
        }

        if (value.CustomerUserId.HasValue)
        {
            result.CustomerUserId = value.CustomerUserId.Value.ToString();
        }

        result.Items.AddRange(value.Items.Select(Map));
        result.KitchenStationIds.AddRange(value.KitchenStationIds.Select(id => id.ToString()));
        return result;
    }

    public static SelectionDTO ReadSelection(SelectionInfo value)
    {
        return new SelectionDTO
        {
            ItemId = Guid.Parse(value.ItemId),
            Quantity = value.Quantity,
            Note = value.HasNote ? value.Note : null,
            Options = value.Options.Select(option => new OptionSelectionDTO
            {
                OptionId = Guid.Parse(option.OptionId),
                Quantity = option.Quantity
            }).ToList()
        };
    }

    public static KitchenTaskOptionInfo Map(KitchenTaskOptionDTO value)
    {
        return new KitchenTaskOptionInfo
        {
            OptionId = value.OptionId.ToString(),
            Name = value.Name,
            Quantity = value.Quantity
        };
    }

    public static KitchenTaskInfo Map(KitchenTaskDTO value)
    {
        var result = new KitchenTaskInfo
        {
            Channel = value.Channel,
            KitchenTaskId = value.KitchenTaskId.ToString(),
            KitchenStationId = value.KitchenStationId.ToString(),
            KitchenStationCode = value.KitchenStationCode,
            KitchenStationName = value.KitchenStationName,
            OrderItemId = value.OrderItemId.ToString(),
            OrderId = value.OrderId.ToString(),
            OrderNumber = value.OrderNumber,
            TableSessionId = value.TableSessionId.ToString() ?? string.Empty,
            ItemId = value.ItemId.ToString(),
            NameSnapshot = value.NameSnapshot,
            Quantity = value.Quantity,
            Status = value.Status,
            Priority = value.Priority,
            QueuedAt = value.QueuedAt.ToString("O", CultureInfo.InvariantCulture),
            IsLate = value.IsLate,
            Version = value.Version
        };

        if (value.OriginalTableId.HasValue)
        {
            result.OriginalTableId = value.OriginalTableId.Value.ToString();
        }

        if (value.Note is not null)
        {
            result.Note = value.Note;
        }

        if (value.CookingAt.HasValue)
        {
            result.CookingAt = value.CookingAt.Value.ToString("O", CultureInfo.InvariantCulture);
        }

        if (value.ReadyAt.HasValue)
        {
            result.ReadyAt = value.ReadyAt.Value.ToString("O", CultureInfo.InvariantCulture);
        }

        if (value.EstimatedMinutes.HasValue && value.EstimatedMinutes.Value > 0)
        {
            result.EstimatedMinutes = value.EstimatedMinutes.Value;
        }

        if (value.EstimatedMinutes.HasValue && value.EstimatedMinutes.Value > 0)
        {
            result.EstimatedMinutes = value.EstimatedMinutes.Value;
        }

        if (value.DueAt.HasValue)
        {
            result.DueAt = value.DueAt.Value.ToString("O", CultureInfo.InvariantCulture);
        }

        if (value.CustomerUserId.HasValue)
        {
            result.CustomerUserId = value.CustomerUserId.Value.ToString();
        }

        if (!string.IsNullOrEmpty(value.OrderStatus))
        {
            result.OrderStatus = value.OrderStatus;
        }

        result.Options.AddRange(value.Options.Select(Map));
        return result;
    }

    public static KitchenSummaryReply Map(KitchenSummaryDTO value)
    {
        return new KitchenSummaryReply
        {
            PendingCount = value.PendingCount,
            CookingCount = value.CookingCount,
            ReadyCount = value.ReadyCount,
            AvgCookingTimeMinutes = value.AvgCookingTimeMinutes
        };
    }

    public static OrderDeliveryInfo MapDelivery(OrderDeliveryDTO value)
    {
        var result = new OrderDeliveryInfo
        {
            Provider = value.Provider,
            ServiceType = value.ServiceType,
            Status = value.Status,
            FeeAmount = value.FeeAmount.ToString(CultureInfo.InvariantCulture),
            Currency = value.Currency
        };
        if (value.QuotationId is not null)
        {
            result.QuotationId = value.QuotationId;
        }

        if (value.ExternalOrderId is not null)
        {
            result.ExternalOrderId = value.ExternalOrderId;
        }

        if (value.ShareLink is not null)
        {
            result.ShareLink = value.ShareLink;
        }

        if (value.DriverId is not null)
        {
            result.DriverId = value.DriverId;
        }

        if (value.DriverName is not null)
        {
            result.DriverName = value.DriverName;
        }

        if (value.DriverPhone is not null)
        {
            result.DriverPhone = value.DriverPhone;
        }

        if (value.DriverPlate is not null)
        {
            result.DriverPlate = value.DriverPlate;
        }

        if (value.LastError is not null)
        {
            result.LastError = value.LastError;
        }

        if (value.UpdatedAt.HasValue)
        {
            result.UpdatedAt = value.UpdatedAt.Value.ToString("O", CultureInfo.InvariantCulture);
        }

        return result;
    }
}
