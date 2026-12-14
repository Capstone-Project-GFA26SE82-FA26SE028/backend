using Billing.DAL.Models;

namespace Billing.DAL.DTOs;

// A read result, not a persisted entity or a new database table.
public sealed record RestaurantReportSource(
    IReadOnlyList<Payment> Payments,
    IReadOnlyList<OnlinePayment> OnlineSales,
    IReadOnlyList<OnlinePayment> OnlineRefunds,
    int MissingPaymentTimes,
    int MissingRefundTimes,
    int UnverifiedDineInRefunds)
{
    public bool RefundLedgerAvailable { get; init; }
    public IReadOnlyList<Refund> DineInRefunds { get; init; } = [];
}
