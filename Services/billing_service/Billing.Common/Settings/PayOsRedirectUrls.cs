using Billing.Common.Exceptions;

namespace Billing.Common.Settings;

public static class PayOsRedirectUrls
{
    public static string Resolve(string? configured, string? fallback, params string?[] apiUrls)
    {
        return TryResolve(configured, fallback, apiUrls)
            ?? throw new BillingException(409, "Máy chủ cần cấu hình URL return/cancel PayOS trỏ tới giao diện khách hàng, tách khỏi URL API/webhook.");
    }

    public static string? TryResolve(string? configured, string? fallback, params string?[] apiUrls)
    {
        var saved = Parse(configured);
        var server = Parse(fallback);
        bool IsApi(Uri value)
        {
            return value.Host.StartsWith("api.", StringComparison.OrdinalIgnoreCase)
                || apiUrls.Select(Parse).Any(api => api is not null && SameOrigin(value, api))
                || (server is not null && value.Host.Equals("api." + server.Host, StringComparison.OrdinalIgnoreCase));
        }

        if (saved is not null && !saved.IsLoopback && !IsApi(saved))
        {
            return saved.AbsoluteUri;
        }

        if (server is not null && !IsApi(server))
        {
            return server.AbsoluteUri;
        }

        return null;
    }

    private static Uri? Parse(string? value)
    {
        var text = value?.Trim();
        return text is not null && text.Length <= 1900 && !text.Any(char.IsControl)
            && Uri.TryCreate(text, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0
            ? uri : null;
    }

    private static bool SameOrigin(Uri first, Uri second)
    {
        return first.Scheme == second.Scheme && first.Host.Equals(second.Host, StringComparison.OrdinalIgnoreCase)
            && first.Port == second.Port;
    }
}
