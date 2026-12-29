namespace OrderSystem.Contracts.Events;

public sealed record OrderCreatedEvent(
    Guid EventId,
    Guid OrderId,
    string OrderNumber,
    string CustomerName,
    string? CustomerEmail,
    decimal TotalAmount,
    int ItemCount,
    DateTime CreatedAtUtc,
    string? CorrelationId = null
);

public sealed record OrderStatusChangedEvent(
    Guid EventId,
    Guid OrderId,
    string OrderNumber,
    string CustomerName,
    OrderStatus? PreviousStatus,
    OrderStatus NewStatus,
    string Message,
    string? FailureReason,
    DateTime ChangedAtUtc,
    string? CorrelationId = null
);
