using System.Globalization;
using Backend.Contracts.Customer;
using Customer.Common.DTOs;

namespace Customer.API.GrpcServices;

public static class CustomerMapping
{
    public static CustomerInfo Map(CustomerDTO dto)
    {
        return new CustomerInfo
        {
            CustomerId = dto.CustomerId.ToString(),
            NormalizedPhone = dto.NormalizedPhone,
            CustomerName = dto.CustomerName,
            LoyaltyTierId = dto.LoyaltyTierId.ToString(),
            LoyaltyTierName = dto.LoyaltyTierName,
            LoyaltyTierCode = dto.LoyaltyTierCode,
            DiscountPercent = dto.DiscountPercent.ToString("0.##", CultureInfo.InvariantCulture),
            AvailablePoints = dto.AvailablePoints,
            TotalSpent = dto.TotalSpent.ToString("0.##", CultureInfo.InvariantCulture),
            MoneyPerRedeemedPoint = dto.MoneyPerRedeemedPoint.ToString("0.##", CultureInfo.InvariantCulture)
        };
    }

    public static LoyaltyTierInfo Map(LoyaltyTierDTO dto)
    {
        return new LoyaltyTierInfo
        {
            LoyaltyTierId = dto.LoyaltyTierId.ToString(),
            LoyaltyTierCode = dto.LoyaltyTierCode,
            LoyaltyTierName = dto.LoyaltyTierName,
            RequiredSpend = dto.RequiredSpend.ToString("0.##"),
            DiscountPercent = dto.DiscountPercent.ToString("0.##")
        };
    }

    public static FeedbackInfo Map(FeedbackDTO dto)
    {
        var reply = new FeedbackInfo
        {
            FeedbackId = dto.FeedbackId.ToString(),
            OrderRef = dto.OrderRef.ToString(),
            Star = dto.Star,
            SubmittedAt = dto.SubmittedAt.ToString("o")
        };

        if (dto.CustomerId.HasValue)
        {
            reply.CustomerId = dto.CustomerId.Value.ToString();
        }

        if (dto.CustomerName is not null)
        {
            reply.CustomerName = dto.CustomerName;
        }

        if (dto.Comment is not null)
        {
            reply.Comment = dto.Comment;
        }

        if (dto.Items is not null)
        {
            foreach (var item in dto.Items)
            {
                var mappedItem = new FeedbackItemInfo
                {
                    OrderItemRef = item.OrderItemRef.ToString(),
                    Star = item.Star
                };

                if (item.Comment is not null)
                {
                    mappedItem.Comment = item.Comment;
                }

                reply.Items.Add(mappedItem);
            }
        }

        return reply;
    }

    public static LoyaltyPolicyInfo Map(LoyaltyPolicyDTO dto)
    {
        return new LoyaltyPolicyInfo
        {
            PolicyId = dto.PolicyId.ToString(),
            RestaurantId = dto.RestaurantId?.ToString() ?? string.Empty,
            Version = dto.Version,
            SpendPerPoint = dto.SpendPerPoint.ToString("0.##"),
            MoneyPerRedeemedPoint = dto.MoneyPerRedeemedPoint.ToString("0.##"),
            EffectiveFrom = dto.EffectiveFrom.ToString("o")
        };
    }
}

