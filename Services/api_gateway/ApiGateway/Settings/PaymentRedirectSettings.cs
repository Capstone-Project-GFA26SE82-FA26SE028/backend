namespace ApiGateway.Settings;

public sealed class PaymentRedirectSettings
{
    public string ReturnUrl { get; set; } = string.Empty;
    public string CancelUrl { get; set; } = string.Empty;
}
