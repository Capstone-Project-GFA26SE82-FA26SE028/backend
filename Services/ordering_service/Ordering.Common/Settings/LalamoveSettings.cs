namespace Ordering.Common.Settings;

public sealed class LalamoveSettings
{
    public string BaseUrl { get; set; } = "https://rest.sandbox.lalamove.com";
    public string Market { get; set; } = "VN";
    public string ApiKey { get; set; } = string.Empty;
    public string ApiSecret { get; set; } = string.Empty;
    public string ServiceType { get; set; } = "MOTORCYCLE";
    public string Language { get; set; } = "vi_VN";
    public string WebhookPath { get; set; } = "/api/delivery/lalamove/webhook";
    public int TimeoutSeconds { get; set; } = 15;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(ApiSecret);
}
