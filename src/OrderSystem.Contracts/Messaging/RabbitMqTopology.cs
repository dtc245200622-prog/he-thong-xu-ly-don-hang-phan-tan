namespace OrderSystem.Contracts.Messaging;

public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public string HostName { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string UserName { get; set; } = "guest";
    public string Password { get; set; } = "guest";
    public string VirtualHost { get; set; } = "/";
    public int MaxRetries { get; set; } = 3;
}

public static class RabbitMqTopology
{
    public const string OrdersExchange = "orders.events";
    public const string DeadLetterExchange = "orders.dlx";

    public const string OrderCreatedRoutingKey = "order.created";
    public const string OrderStatusChangedRoutingKey = "order.status.changed";

    public const string OrderCreatedQueue = "order.created.queue";
    public const string OrderCreatedDeadLetterQueue = "order.created.dlq";
    public const string OrderCreatedDeadLetterRoutingKey = "order.created.dlq";

    public const string OrderStatusChangedNotificationQueue = "order.status.changed.notification.queue";
    public const string OrderStatusChangedDeadLetterQueue = "order.status.changed.dlq";
    public const string OrderStatusChangedDeadLetterRoutingKey = "order.status.changed.dlq";

    public const string RetryCountHeader = "x-retry-count";
    public const string CorrelationIdHeader = "X-Correlation-ID";
}
