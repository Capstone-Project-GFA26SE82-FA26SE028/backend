using System.Data;
using Billing.BLL.Interfaces;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.Common.Settings;
using Billing.DAL.Interfaces;
using Billing.DAL.Models;
using Microsoft.Extensions.Options;
using Shared.Persistence.Interfaces;
using Shared.Persistence.RestaurantIsolation;

namespace Billing.BLL.Implements;

public sealed class PaymentProviderConfigService(IPaymentProviderConfigRepository repository,
    IUnitOfWork work, IBillingAccess access, RestaurantDataScope scope, IPaymentProviderSecrets secrets,
    IOptions<PaymentProviderConfigurationSettings> settings, IPayOsTestClient testClient,
    IOptionsMonitor<PayOsSettings>? payOsDefaults = null) : IPaymentProviderConfigService
{
    public async Task<PayOsConfigurationDTO> GetById(Guid restaurantId, CancellationToken ct)
    {
        await Authorize(restaurantId, ct);
        return Map(restaurantId, await repository.GetByRestaurantAsync(restaurantId, ct));
    }

    public async Task<PayOsConfigurationDTO> Update(Guid restaurantId, SavePayOsConfigurationDTO request, CancellationToken ct)
    {
        await Authorize(restaurantId, ct);
        var defaults = payOsDefaults?.CurrentValue ?? new PayOsSettings();
        var returnUrl = string.IsNullOrWhiteSpace(request.ReturnUrl)
            || IsLoopback(request.ReturnUrl)
            ? defaults.ReturnUrl
            : request.ReturnUrl;
        var cancelUrl = string.IsNullOrWhiteSpace(request.CancelUrl)
            || IsLoopback(request.CancelUrl)
            ? defaults.CancelUrl
            : request.CancelUrl;

        if (!Token(request.ClientId, 255) || !Https(returnUrl) || !Https(cancelUrl))
        {
            throw new BillingException(400, "Vui lòng nhập Client ID và cấu hình đường dẫn return, cancel HTTPS cho PayOS.");
        }

        var webhook = Webhook(restaurantId);
        return await work.ExecuteInTransactionAsync(async () =>
        {
            var configuration = await repository.GetByRestaurantAsync(restaurantId, ct);

            if (configuration is null)
            {
                if (!Token(request.ApiKey, 512) || !Token(request.ChecksumKey, 512))
                {
                    throw new BillingException(400, "Vui lòng nhập đầy đủ API Key và Checksum Key khi cấu hình lần đầu.");
                }

                configuration = new PaymentProviderConfig
                {
                    PaymentProviderConfigId = Guid.NewGuid(),
                    RestaurantId = restaurantId,
                    Provider = "PayOS"
                };
                repository.Create(configuration);
            }

            configuration.ClientId = request.ClientId;

            if (!string.IsNullOrWhiteSpace(request.ApiKey) && !string.IsNullOrWhiteSpace(request.ChecksumKey))
            {
                if (!Token(request.ApiKey, 512) || !Token(request.ChecksumKey, 512))
                {
                    throw new BillingException(400, "API Key hoặc Checksum Key không hợp lệ.");
                }

                configuration.SecretReference = secrets.Protect(restaurantId, new PayOsCredentials
                {
                    ApiKey = request.ApiKey,
                    ChecksumKey = request.ChecksumKey
                });
            }
            configuration.ReturnUrl = returnUrl;
            configuration.CancelUrl = cancelUrl;
            configuration.WebhookUrl = webhook;
            configuration.Enabled = request.Enabled;
            configuration.IsVerified = false;
            return Map(restaurantId, configuration);
        }, IsolationLevel.Serializable, ct);
    }

    public async Task<PayOsProviderResult> TestQr(Guid restaurantId, TestPayOsConfigurationDTO request, CancellationToken ct)
    {
        await Authorize(restaurantId, ct);
        var defaults = payOsDefaults?.CurrentValue ?? new PayOsSettings();

        var clientId = request.ClientId.Trim();
        var apiKey = request.ApiKey.Trim();
        var checksumKey = request.ChecksumKey.Trim();
        var hasNewCredentials = clientId.Length > 0 || apiKey.Length > 0 || checksumKey.Length > 0;
        if (request.UseSavedConfiguration && hasNewCredentials)
        {
            throw new BillingException(400, "Chọn cấu hình đã lưu hoặc nhập bộ khóa mới để kiểm tra.");
        }

        if (!hasNewCredentials)
        {
            var saved = await repository.GetByRestaurantAsync(restaurantId, ct)
                ?? throw new BillingException(409, "Nhà hàng chưa cấu hình PayOS. Vui lòng nhập đủ Client ID, API Key và Checksum Key.");
            var credentials = secrets.Unprotect(restaurantId, saved.SecretReference);
            return await testClient.CreateTestAsync(saved.ClientId, credentials,
                RedirectUrl(saved.ReturnUrl, defaults.ReturnUrl), RedirectUrl(saved.CancelUrl, defaults.CancelUrl), ct);
        }

        if (!Token(clientId, 255) || !Token(apiKey, 512) || !Token(checksumKey, 512))
        {
            throw new BillingException(400, "Vui lòng cung cấp đầy đủ Client ID, API Key và Checksum Key hợp lệ.");
        }

        return await testClient.CreateTestAsync(clientId, new PayOsCredentials
        {
            ApiKey = apiKey,
            ChecksumKey = checksumKey
        }, defaults.ReturnUrl, defaults.CancelUrl, ct);
    }

    private async Task Authorize(Guid restaurantId, CancellationToken ct)
    {
        if (restaurantId == Guid.Empty)
        {
            throw new BillingException(400, "Vui lòng chọn nhà hàng.");
        }

        var actor = await access.GetCurrentScopeAsync(restaurantId, ct);
        if (actor.RoleId != "admin" || actor.IsAdministrator || !actor.RestaurantIds.Contains(restaurantId))
        {
            throw new BillingException(403, "Chỉ admin được phân công tại nhà hàng này mới được cấu hình PayOS.");
        }

        scope.Select(restaurantId);
    }

    private string Webhook(Guid restaurantId)
    {
        var rawBase = string.IsNullOrWhiteSpace(settings.Value.WebhookBaseUrl)
            ? "http://localhost:5000"
            : settings.Value.WebhookBaseUrl;
        var baseUrl = rawBase.TrimEnd('/');
        if (!Https(baseUrl) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            throw new BillingException(409, "Máy chủ chưa cấu hình PaymentProviderConfiguration:WebhookBaseUrl HTTPS.");
        }

        return baseUrl + $"/api/restaurants/{restaurantId}/payments/payos/webhook";
    }

    private PayOsConfigurationDTO Map(Guid restaurantId, PaymentProviderConfig? value)
    {
        return new PayOsConfigurationDTO
        {
            RestaurantId = restaurantId,
            Configured = value is not null,
            ClientId = value?.ClientId ?? string.Empty,
            Enabled = value?.Enabled ?? false,
            ReturnUrl = RedirectUrl(value?.ReturnUrl, payOsDefaults?.CurrentValue.ReturnUrl),
            CancelUrl = RedirectUrl(value?.CancelUrl, payOsDefaults?.CurrentValue.CancelUrl),
            WebhookUrl = value?.WebhookUrl ?? Webhook(restaurantId)
        };
    }

    private static bool Token(string value, int max)
    {
        return !string.IsNullOrWhiteSpace(value) && value.Length <= max && value.All(character => character is >= '!' and <= '~');
    }

    private static string RedirectUrl(string? configured, string? fallback)
    {
        return string.IsNullOrWhiteSpace(configured) || IsLoopback(configured)
            ? fallback?.Trim() ?? string.Empty
            : configured.Trim();
    }

    private static bool IsLoopback(string? value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.IsLoopback;
    }

    private static bool Https(string value)
    {
        return value.Length <= 1900 && Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            && uri.UserInfo.Length == 0;
    }
}
