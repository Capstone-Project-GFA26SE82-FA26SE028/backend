namespace Shared.Common.Messaging;

public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public bool Enabled { get; set; }

    public string Host { get; set; } = "localhost";

    public int Port { get; set; } = 5672;

    public string VirtualHost { get; set; } = "/";

    public string Username { get; set; } = "guest";

    public string Password { get; set; } = "guest";

    public string Exchange { get; set; } = "apsrp.events";

    public string DeadLetterExchange { get; set; } = "apsrp.dlx";

    public int MaxRetryCount { get; set; } = 3;

    public ushort PrefetchCount { get; set; } = 16;

    public bool IsConfigured()
    {
        return Enabled && !string.IsNullOrWhiteSpace(Host) && Port is > 0 and <= 65535;
    }
}
