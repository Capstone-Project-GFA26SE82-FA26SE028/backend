using ApiGateway.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace ApiGateway.Controllers.Billing;

[ApiController]
[Route("payment")]
public sealed class PaymentRedirectController(IOptions<PaymentRedirectSettings> settings) : ControllerBase
{
    private static readonly string[] ProviderQueryKeys = ["code", "id", "cancel", "status", "orderCode"];

    [HttpGet("success")]
    public IActionResult Success()
    {
        return Forward(settings.Value.ReturnUrl);
    }

    [HttpGet("cancel")]
    public IActionResult Cancel()
    {
        return Forward(settings.Value.CancelUrl);
    }

    private IActionResult Forward(string destination)
    {
        Response.Headers.CacheControl = "no-store";
        // A browser return is only navigation. Payment settlement still requires provider verification.
        if (destination.Length > 1900 || destination.Any(char.IsControl)
            || !Uri.TryCreate(destination, UriKind.Absolute, out var target)
            || (target.Scheme != Uri.UriSchemeHttps && !(target.Scheme == Uri.UriSchemeHttp && target.IsLoopback))
            || target.UserInfo.Length > 0 || target.Fragment.Length > 0
            || target.Host.StartsWith("api.", StringComparison.OrdinalIgnoreCase)
            || (target.Host.Equals(Request.Host.Host, StringComparison.OrdinalIgnoreCase)
                && target.Port == (Request.Host.Port ?? (target.Scheme == Uri.UriSchemeHttps ? 443 : 80))))
        {
            return Problem(statusCode: 503, detail: "Máy chủ chưa cấu hình URL giao diện nhận kết quả PayOS hợp lệ.");
        }

        var query = QueryHelpers.ParseQuery(target.Query);
        foreach (var key in ProviderQueryKeys)
        {
            if (Request.Query.TryGetValue(key, out var values))
            {
                if (values.Count != 1 || values[0]?.Length > 512)
                {
                    return BadRequest(new { message = "Tham số quay về từ PayOS không hợp lệ." });
                }

                query[key] = values;
            }
        }

        var url = new UriBuilder(target)
        {
            Query = QueryString.Create(query).ToUriComponent().TrimStart('?')
        };
        return Redirect(url.Uri.AbsoluteUri);
    }
}
