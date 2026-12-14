using System.Text.Json;
using Billing.Common.DTOs;

namespace Billing.BLL.Implements;

internal static class ReportSnapshotReader
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static BillItemSnapshot? Read(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            var item = JsonSerializer.Deserialize<BillItemSnapshot>(value, Json);
            return item?.Options is null || item.Options.Any(option => option is null) ? null : item;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            return null;
        }
    }
}
