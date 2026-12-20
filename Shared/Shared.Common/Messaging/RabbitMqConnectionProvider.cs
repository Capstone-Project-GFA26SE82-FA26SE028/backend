using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Shared.Common.Messaging;

public sealed class RabbitMqConnectionProvider(
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqConnectionProvider> logger) : IAsyncDisposable
{
    private readonly SemaphoreSlim _sync = new(1, 1);
    private IConnection? _connection;

    public RabbitMqOptions Options => options.Value;

    public async Task<IConnection?> GetConnectionAsync(CancellationToken ct)
    {
        if (!Options.IsConfigured())
        {
            return null;
        }

        if (_connection is { IsOpen: true })
        {
            return _connection;
        }

        await _sync.WaitAsync(ct);
        try
        {
            if (_connection is { IsOpen: true })
            {
                return _connection;
            }

            if (_connection is not null)
            {
                await _connection.DisposeAsync();
                _connection = null;
            }

            var factory = new ConnectionFactory
            {
                HostName = Options.Host,
                Port = Options.Port,
                VirtualHost = string.IsNullOrWhiteSpace(Options.VirtualHost) ? "/" : Options.VirtualHost,
                UserName = Options.Username,
                Password = Options.Password,
                AutomaticRecoveryEnabled = true,
                NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
                RequestedConnectionTimeout = TimeSpan.FromSeconds(5)
            };

            _connection = await factory.CreateConnectionAsync(ct);
            await using var channel = await _connection.CreateChannelAsync(cancellationToken: ct);
            await RabbitMqTopology.DeclareExchangesAsync(channel, Options, ct);
            logger.LogInformation("Connected to RabbitMQ broker at {Host}:{Port}.", Options.Host, Options.Port);
            return _connection;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Unable to connect to RabbitMQ broker at {Host}:{Port}.", Options.Host, Options.Port);
            return null;
        }
        finally
        {
            _sync.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _sync.WaitAsync();
        try
        {
            if (_connection is not null)
            {
                await _connection.DisposeAsync();
                _connection = null;
            }
        }
        finally
        {
            _sync.Release();
            _sync.Dispose();
        }
    }
}
