namespace ApiGateway.Settings;

public sealed class VietMapSettings
{
    public string BaseUrl { get; set; } = "https://maps.vietmap.vn/api";
    public string ApiKey { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 8;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);
}
