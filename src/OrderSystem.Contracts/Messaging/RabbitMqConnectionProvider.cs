using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace OrderSystem.Contracts.Messaging;

public sealed class RabbitMqConnectionProvider : IAsyncDisposable
{
    private readonly RabbitMqOptions _options;
    private readonly ILogger<RabbitMqConnectionProvider> _logger;
    private readonly SemaphoreSlim _sync = new(1, 1);
    private IConnection? _connection;
    private bool _disposed;

    public bool IsConnected => _connection is { IsOpen: true };

    public RabbitMqConnectionProvider(
        IOptions<RabbitMqOptions> options,
        ILogger<RabbitMqConnectionProvider> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task<IConnection> GetConnectionAsync(CancellationToken cancellationToken = default)
    {
        if (_connection is { IsOpen: true })
        {
            return _connection;
        }

        await _sync.WaitAsync(cancellationToken);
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
                HostName = _options.HostName,
                Port = _options.Port,
                UserName = _options.UserName,
                Password = _options.Password,
                VirtualHost = _options.VirtualHost,
                AutomaticRecoveryEnabled = true,
                TopologyRecoveryEnabled = true,
                NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
                RequestedHeartbeat = TimeSpan.FromSeconds(30)
            };

            _logger.LogInformation(
                "Connecting to RabbitMQ at {Host}:{Port} (vhost: {VHost})...",
                _options.HostName, _options.Port, _options.VirtualHost);

            _connection = await factory.CreateConnectionAsync(cancellationToken);
            _logger.LogInformation("Connected to RabbitMQ successfully.");
            return _connection;
        }
        finally
        {
            _sync.Release();
        }
    }

    public static async Task EnsureTopologyAsync(IChannel channel, CancellationToken cancellationToken = default)
    {
        await channel.ExchangeDeclareAsync(
            exchange: RabbitMqTopology.OrdersExchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.ExchangeDeclareAsync(
            exchange: RabbitMqTopology.DeadLetterExchange,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        // Dead letter queues
        await channel.QueueDeclareAsync(
            queue: RabbitMqTopology.OrderCreatedDeadLetterQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: RabbitMqTopology.OrderCreatedDeadLetterQueue,
            exchange: RabbitMqTopology.DeadLetterExchange,
            routingKey: RabbitMqTopology.OrderCreatedDeadLetterRoutingKey,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: RabbitMqTopology.OrderStatusChangedDeadLetterQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: RabbitMqTopology.OrderStatusChangedDeadLetterQueue,
            exchange: RabbitMqTopology.DeadLetterExchange,
            routingKey: RabbitMqTopology.OrderStatusChangedDeadLetterRoutingKey,
            arguments: null,
            cancellationToken: cancellationToken);

        // Primary queues with DLX
        var orderCreatedArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = RabbitMqTopology.DeadLetterExchange,
            ["x-dead-letter-routing-key"] = RabbitMqTopology.OrderCreatedDeadLetterRoutingKey
        };

        await channel.QueueDeclareAsync(
            queue: RabbitMqTopology.OrderCreatedQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: orderCreatedArgs,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: RabbitMqTopology.OrderCreatedQueue,
            exchange: RabbitMqTopology.OrdersExchange,
            routingKey: RabbitMqTopology.OrderCreatedRoutingKey,
            arguments: null,
            cancellationToken: cancellationToken);

        var statusChangedArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = RabbitMqTopology.DeadLetterExchange,
            ["x-dead-letter-routing-key"] = RabbitMqTopology.OrderStatusChangedDeadLetterRoutingKey
        };

        await channel.QueueDeclareAsync(
            queue: RabbitMqTopology.OrderStatusChangedNotificationQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: statusChangedArgs,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: RabbitMqTopology.OrderStatusChangedNotificationQueue,
            exchange: RabbitMqTopology.OrdersExchange,
            routingKey: RabbitMqTopology.OrderStatusChangedRoutingKey,
            arguments: null,
            cancellationToken: cancellationToken);
    }

    public async Task PublishJsonAsync(
        string routingKey,
        string jsonPayload,
        string messageType,
        Guid messageId,
        CancellationToken cancellationToken = default)
    {
        var connection = await GetConnectionAsync(cancellationToken);
        var channelOptions = new CreateChannelOptions(
            publisherConfirmationsEnabled: true,
            publisherConfirmationTrackingEnabled: true);

        await using var channel = await connection.CreateChannelAsync(channelOptions, cancellationToken);
        await EnsureTopologyAsync(channel, cancellationToken);

        var body = Encoding.UTF8.GetBytes(jsonPayload);
        var properties = new BasicProperties
        {
            ContentType = "application/json",
            ContentEncoding = "utf-8",
            DeliveryMode = DeliveryModes.Persistent,
            MessageId = messageId.ToString(),
            Type = messageType,
            Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        };

        await channel.BasicPublishAsync(
            exchange: RabbitMqTopology.OrdersExchange,
            routingKey: routingKey,
            mandatory: false,
            basicProperties: properties,
            body: body,
            cancellationToken: cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }
        _sync.Dispose();
    }
}
